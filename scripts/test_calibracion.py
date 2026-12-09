#!/usr/bin/env python3
"""Self-checks for the per-shift station release (calibracion_turno.py).

Run: python3 scripts/test_calibracion.py
No frameworks, plain asserts. Exits non-zero on failure.
"""
import contextlib
import csv
import io
import json
import math
import os
import random
import struct
import sys
import tempfile
import traceback
import wave
from datetime import datetime
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import calibracion_turno as ct
import db_chart

RATE = ct.SAMPLE_RATE
OFFSET = 122.0                      # spl_offset_db used by every test station
DAY_SHIFT = datetime(2026, 12, 7, 9, 30)


def station(tmp, **overrides):
    """A configured station in tmp, with the real 860-2747 calibration files."""
    cfg = {"estacion": "EST-01", "ears_serial": "860-2747", "golden_unit_id": "GU-01",
           "spl_offset_db": OFFSET, "golden_volume_pct": 60} | overrides
    (tmp / "config.json").write_text(json.dumps({"endpoint": "", "calibracion": cfg}), encoding="utf-8")
    ct.CONFIG_DIRS = [tmp]
    os.chdir(tmp)


def amplitude_for_spl(spl, channel, ears="860-2747"):
    """Sine peak amplitude that the station reads as `spl` dB SPL on that channel."""
    raw = ct.raw_at(ct.load_raw(ears, channel), ct.TONE_HZ)
    dbfs = spl - OFFSET + raw
    return math.sqrt(2) * 10 ** (dbfs / 20)


def write_wav(path, left, right, rate=RATE, seconds=4.0):
    n = int(rate * seconds)
    frames = bytearray()
    for i in range(n):
        for gen in (left, right):
            v = max(-1.0, min(1.0, gen(i, rate)))
            frames += struct.pack("<h", int(v * 32767))
    with wave.open(str(path), "wb") as wf:
        wf.setnchannels(2)
        wf.setsampwidth(2)
        wf.setframerate(rate)
        wf.writeframes(bytes(frames))
    return path


def tone(amp):
    return lambda i, rate: amp * math.sin(2 * math.pi * ct.TONE_HZ * i / rate)


def hiss(spl, seed=3):
    rnd = random.Random(seed)
    amp = 10 ** ((spl - OFFSET) / 20) * math.sqrt(3)   # uniform noise: rms = amp / sqrt(3)
    return lambda i, rate: rnd.uniform(-amp, amp)


def silence(i, rate):
    return 0.0


def recordings(tmp, noise=30.0, golden_l=81.0, golden_r=81.0, rate=RATE, ears="860-2747"):
    write_wav(tmp / "ruido.wav", hiss(noise), hiss(noise, seed=4), rate=rate)    # two capsules, two noises
    write_wav(tmp / "golden_l.wav", tone(amplitude_for_spl(golden_l, "L", ears)), silence, rate=rate)
    write_wav(tmp / "golden_r.wav", silence, tone(amplitude_for_spl(golden_r, "R", ears)), rate=rate)


def run(*args, now=DAY_SHIFT):
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        code = ct.main(list(args), now=now)
    return code, out.getvalue()


def attempt(*extra, now=DAY_SHIFT, employee="12345"):
    return run("--ruido", "ruido.wav", "--golden-l", "golden_l.wav", "--golden-r", "golden_r.wav",
               "--empleado", employee, *extra, now=now)


@contextlib.contextmanager
def ears_units(tmp, *serials):
    """scripts/ears/ holding exactly these units (copies of the real 860-2747 files)."""
    saved, ct.EARS_DIR = ct.EARS_DIR, tmp / "ears"
    src = saved / "8602747"
    try:
        for digits in serials:
            (ct.EARS_DIR / digits).mkdir(parents=True)
            for ch in "LR":
                text = (src / f"{ch}_RAW_8602747.txt").read_text(encoding="utf-8")
                (ct.EARS_DIR / digits / f"{ch}_RAW_{digits}.txt").write_text(
                    text.replace("860-2747", f"{digits[:3]}-{digits[3:]}"), encoding="utf-8")
        yield
    finally:
        ct.EARS_DIR = saved


def record_rows():
    with open(ct.RECORD_FILE, encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


# ---------------------------------------------------------------- tests

def test_raw_files_are_read_and_interpolated(_):
    left = ct.load_raw("860-2747", "L")
    assert left[0][0] == 10.0 and left[-1][0] == 20000.0
    assert abs(ct.raw_at([(900, 0.0), (1100, 1.0)], 1000) - 0.5) < 0.1
    assert ct.raw_at(left, 5) == left[0][1] and ct.raw_at(left, 30000) == left[-1][1]


def test_raw_file_of_another_unit_is_refused(tmp):
    other = tmp / "ears" / "1112222"
    other.mkdir(parents=True)
    src = ct.EARS_DIR / "8602747" / "L_RAW_8602747.txt"
    (other / "L_RAW_1112222.txt").write_bytes(src.read_bytes())
    saved, ct.EARS_DIR = ct.EARS_DIR, tmp / "ears"
    try:
        ct.load_raw("111-2222", "L")
        raise AssertionError("a file whose header names another serial was accepted")
    except ct.ConfigError as e:
        assert "no corresponde" in str(e)
    finally:
        ct.EARS_DIR = saved


def test_shift_boundaries(_):
    # Plant shift 06:00-15:30: one release per day, overtime stays released.
    day = ct.current_shift(ct.DEFAULT_TURNOS, datetime(2026, 12, 8, 6, 0))
    assert day == ("1", datetime(2026, 12, 8, 6, 0))
    assert ct.current_shift(ct.DEFAULT_TURNOS, datetime(2026, 12, 8, 17, 0)) == day
    assert ct.current_shift(ct.DEFAULT_TURNOS, datetime(2026, 12, 9, 5, 59)) == day
    turnos = {"1": "06:00", "2": "14:00", "3": "22:00"}
    assert ct.current_shift(turnos, datetime(2026, 12, 8, 5, 59)) == ("3", datetime(2026, 12, 7, 22, 0))
    assert ct.current_shift(turnos, datetime(2026, 12, 8, 6, 0)) == ("1", datetime(2026, 12, 8, 6, 0))
    assert ct.current_shift(turnos, datetime(2026, 12, 8, 23, 10)) == ("3", datetime(2026, 12, 8, 22, 0))
    assert ct.current_shift({"A": "07:00", "B": "19:00"}, datetime(2026, 12, 8, 3, 0))[0] == "B"


def test_station_identity_needs_no_typing(tmp):
    """Nothing is asked at build time: the PC name, the average E.A.R.S., "sin registrar"."""
    (tmp / "config.json").write_text('{"endpoint": ""}', encoding="utf-8")
    ct.CONFIG_DIRS = [tmp]
    os.chdir(tmp)
    saved = os.environ.get("COMPUTERNAME")
    os.environ["COMPUTERNAME"] = "PC-LINEA-3"
    try:
        with ears_units(tmp, "8602747"):
            code, out = run("--info")
    finally:
        if saved is None:
            del os.environ["COMPUTERNAME"]
        else:
            os.environ["COMPUTERNAME"] = saved
    info = json.loads(out)
    assert code == 0 and info["estacion"] == "PC-LINEA-3", out
    assert info["ears_serial"] == ct.EARS_AVERAGE and info["golden_unit_id"] == ct.DEFAULT_GOLDEN_UNIT_ID

    with ears_units(tmp / "none"):
        code, out = run("--estado")
        assert code == 2 and "No hay archivos de calibracion" in out, out
    station(tmp, ears_serial="860-5180")
    assert json.loads(run("--info")[1])["ears_serial"] == "860-5180", "a named unit gets its own files"


def unidentified_station(tmp):
    """A station with no ears_serial in config.json: detection first, common curve otherwise."""
    cfg = {"estacion": "EST-01", "golden_unit_id": "GU-01", "spl_offset_db": OFFSET}
    (tmp / "config.json").write_text(json.dumps({"calibracion": cfg}), encoding="utf-8")
    ct.CONFIG_DIRS = [tmp]
    os.chdir(tmp)


@contextlib.contextmanager
def windows_reports(*ids):
    saved, ct.windows_device_ids = ct.windows_device_ids, lambda: list(ids)
    try:
        yield
    finally:
        ct.windows_device_ids = saved


def test_common_calibration_is_the_midpoint_of_every_unit(tmp):
    """Units move between PCs: the common curve sits halfway between the extremes at every frequency."""
    unidentified_station(tmp)
    loaded = ct.load_config()
    assert loaded["ears_serial"] == ct.EARS_AVERAGE and not loaded["ears_detected"]
    for ch in "LR":
        units = [ct.raw_at(ct.load_raw(u, ch), ct.TONE_HZ) for u in ct.ears_units()]
        assert len(units) >= 2
        assert abs(ct.raw_at(loaded["raw"][ch], ct.TONE_HZ) - (min(units) + max(units)) / 2) < 1e-9
    # With the 8 real units the worst error is 1.1 dB per side and 1.8 dB in L-R (860-5195).
    assert loaded["ears_uncertainty"] == (1.1, 1.8), loaded["ears_uncertainty"]
    recordings(tmp)
    code, out = attempt()
    assert code == 0 and "E.A.R.S. no identificado" in out and "1.8 dB en L-R" in out, out
    row = record_rows()[0]
    assert row["ID del miniDSP EARS"] == ct.EARS_AVERAGE and "no identificado" in row["Detalle"], row
    station(tmp, turnos={"1": "6:00"})
    assert run("--estado")[0] == 2


def test_windows_serial_picks_the_units_own_files(tmp):
    unidentified_station(tmp)
    with windows_reports("USB\\VID_2752&PID_0019\\8605195", "USB\\VID_2752&PID_0019&MI_00\\7&1A2B&0&0000"):
        loaded = ct.load_config()
        assert loaded["ears_serial"] == "860-5195" and loaded["ears_detected"], loaded["ears_serial"]
        assert loaded["raw"]["L"] == ct.load_raw("860-5195", "L")
        assert json.loads(run("--info")[1])["ears_detected"] is True
        recordings(tmp, ears="860-5195")
        code, out = attempt()
        assert code == 0 and "860-5195 (detectado por Windows)" in out, out
        assert record_rows()[0]["ID del miniDSP EARS"] == "860-5195"
        assert run("--estado")[0] == 0
    # The unit is unplugged or swapped: the release was for 860-5195, so the shift needs a new check.
    with windows_reports("USB\\VID_2752&PID_0019\\8605174"):
        code, out = run("--estado")
        assert code == 1 and "ears_serial" in out, out


def test_detection_only_trusts_one_known_serial(tmp):
    known = "USB\\VID_2752&PID_0019\\8605180"
    assert ct.detect_ears_serial([known]) == "860-5180"
    assert ct.detect_ears_serial(["Micrófono (E.A.R.S. 860-5180)"]) == "860-5180"
    assert ct.detect_ears_serial([]) is None, "nothing reported"
    assert ct.detect_ears_serial([known, "USB\\VID_2752&PID_0019\\8605181"]) is None, "two units"
    assert ct.detect_ears_serial(["USB\\VID_2752&PID_0019\\8609999"]) is None, "unknown unit"
    assert ct.detect_ears_serial(["USB\\VID_2752\\86051801", "7&18605180&0"]) is None, "digits inside a longer id"
    # A serial pinned in config.json wins over whatever Windows reports.
    station(tmp, ears_serial="860-5174")
    with windows_reports(known):
        loaded = ct.load_config()
    assert loaded["ears_serial"] == "860-5174" and not loaded["ears_detected"]


def test_good_station_passes_and_is_released_for_the_shift(tmp):
    station(tmp)
    recordings(tmp)
    code, out = attempt("--entrada", "Microphone (E.A.R.S Gain: 18dB)", "--frecuencia-os", "48000")
    assert code == 0, out
    assert "RESULTADO: PASS" in out
    rows = record_rows()
    assert len(rows) == 1 and rows[0]["Resultado general"] == "PASS"
    assert rows[0]["Estación"] == "EST-01" and rows[0]["ID de la Golden Unit"] == "GU-01"
    assert abs(float(rows[0]["SPL Golden L (dB SPL)"]) - 81.0) <= 0.2
    assert abs(float(rows[0]["SPL Golden R (dB SPL)"]) - 81.0) <= 0.2
    assert float(rows[0]["Ruido L (dBA)"]) < 40
    assert set(ct.RECORD_FIELDS) == set(rows[0])

    assert run("--estado")[0] == 0
    assert run("--estado", now=datetime(2026, 12, 7, 15, 45))[0] == 0, "overtime after 15:30"
    assert run("--estado", now=datetime(2026, 12, 8, 6, 0))[0] == 1, "the next shift must calibrate again"

    # db_chart.py still finds its ambient baseline in the release file.
    baseline = db_chart.load_baseline(tmp / "calibracion.txt")
    assert baseline and baseline["Left"] < -80


def test_each_check_fails_on_its_own(tmp):
    cases = [
        (dict(noise=50.0), "CHECK 1"),
        (dict(golden_l=78.7, golden_r=80.3), "CHECK 2"),
        (dict(golden_l=81.8, golden_r=83.5), "CHECK 3"),
        (dict(golden_l=82.8, golden_r=79.6), "CHECK 4"),
    ]
    for i, (levels, check) in enumerate(cases):
        work = tmp / str(i)
        work.mkdir()
        station(work)
        recordings(work, **levels)
        code, out = attempt()
        assert code == 1, (levels, out)
        failed = [line for line in out.splitlines() if line.startswith("FALLA")]
        assert len(failed) == 1 and check in failed[0], (levels, out)
        assert not (work / "calibracion.txt").exists()
        assert record_rows()[0]["Resultado general"] == "FAIL"


def test_limits_are_inclusive_where_the_requirement_says(tmp):
    station(tmp)
    recordings(tmp, golden_l=79.0, golden_r=81.0)
    code, out = attempt()
    assert code == 0, out
    recordings(tmp, golden_l=79.0, golden_r=81.1)
    assert attempt()[0] == 1          # 2.1 dB apart


def test_bench_problems_fail_the_attempt(tmp):
    station(tmp)
    recordings(tmp, rate=44100)
    code, out = attempt()
    assert code == 1 and "48000 Hz" in out
    recordings(tmp)
    code, out = attempt("--entrada", "Microphone (E.A.R.S Gain: 12dB)")
    assert code == 1 and "ganancia 12 dB" in out
    code, out = attempt("--frecuencia-os", "44100")
    assert code == 1 and "48000 Hz" in out
    write_wav(tmp / "golden_l.wav", tone(1.2), silence)
    code, out = attempt()
    assert code == 1 and "saturacion" in out
    (tmp / "golden_r.wav").unlink()
    code, out = attempt()
    assert code == 1 and "golden_r.wav" in out
    assert [r["Resultado general"] for r in record_rows()] == ["FAIL"] * 5


def test_every_attempt_is_recorded_and_a_fail_revokes_the_release(tmp):
    station(tmp)
    recordings(tmp)
    assert attempt("--intento", "1")[0] == 0
    recordings(tmp, noise=50.0)
    assert attempt("--intento", "2", "--comentarios", "ruido de montacargas")[0] == 1
    assert run("--estado")[0] == 1, "the latest attempt decides"
    rows = record_rows()
    assert [(r["Intento"], r["Resultado general"]) for r in rows] == [("1", "PASS"), ("2", "FAIL")]
    assert rows[1]["Comentarios"] == "ruido de montacargas"
    assert "CHECK 1" in rows[1]["Detalle"]
    assert (tmp / ct.RECORD_FILE).read_bytes().count(b"\xef\xbb\xbf") == 1


def test_release_follows_the_station_identity(tmp):
    station(tmp)
    recordings(tmp)
    assert attempt()[0] == 0
    station(tmp, golden_unit_id="GU-02")
    code, out = run("--estado")
    assert code == 1 and "golden_unit_id" in out


def test_no_record_no_release(tmp):
    station(tmp)
    recordings(tmp)
    (tmp / ct.RECORD_FILE).mkdir()          # stands in for a file Excel keeps locked
    code, out = attempt()
    assert code == 2 and "registro_calibracion.csv" in out
    assert not (tmp / "calibracion.txt").exists()
    # An earlier PASS of this shift does not survive an attempt that went unrecorded.
    (tmp / ct.RECORD_FILE).rmdir()
    assert attempt()[0] == 0 and run("--estado")[0] == 0
    (tmp / ct.RECORD_FILE).unlink()
    (tmp / ct.RECORD_FILE).mkdir()
    assert attempt()[0] == 2 and run("--estado")[0] == 1


def test_employee_number_is_required(tmp):
    station(tmp)
    recordings(tmp)
    code, _ = attempt(employee="  ")
    assert code == 2
    assert not (tmp / ct.RECORD_FILE).exists()


def test_unmeasured_offset_and_volume_use_the_estimate(tmp):
    station(tmp, spl_offset_db=None, golden_volume_pct=None)
    recordings(tmp)
    code, out = attempt()
    assert code == 0 and "estimado" in out, out
    assert "SPL estimado" in record_rows()[0]["Detalle"]
    assert json.loads(run("--info")[1])["golden_volume_pct"] == ct.DEFAULT_GOLDEN_VOLUME_PCT
    assert "volumen 50%, tono -6 dBFS" in out
    station(tmp, spl_offset_db="122", golden_volume_pct=150, golden_tono_dbfs=0)
    code, out = run("--info")
    assert code == 2 and "spl_offset_db" in out and "golden_volume_pct" in out and "golden_tono_dbfs" in out


def test_configure_is_optional_and_checks_the_serial(tmp):
    ct.CONFIG_DIRS = [tmp]
    (tmp / "config.json").write_text('{"endpoint": "https://plus.example/api"}', encoding="utf-8")
    # Serial without calibration files is refused, Enter keeps the average.
    answers = iter(["EST-07", "999-9999", "", "GU-07"])
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        assert ct.configure(ask=lambda _: next(answers)) == 0
    data = json.loads((tmp / "config.json").read_text(encoding="utf-8"))
    assert data["endpoint"] == "https://plus.example/api", "other settings are kept"
    assert data["calibracion"] == {"estacion": "EST-07", "ears_serial": ct.EARS_AVERAGE, "golden_unit_id": "GU-07"}
    assert "No esta el archivo" in out.getvalue()

    def closed(_):
        raise EOFError
    before = (tmp / "config.json").read_text(encoding="utf-8")
    with contextlib.redirect_stdout(io.StringIO()):
        assert ct.configure(ask=closed) == 2
    assert (tmp / "config.json").read_text(encoding="utf-8") == before


def rumble(spl, hz=20.0):
    amp = math.sqrt(2) * 10 ** ((spl - OFFSET) / 20)
    return lambda i, rate: amp * math.sin(2 * math.pi * hz * i / rate)


def mix(*gens):
    return lambda i, rate: sum(g(i, rate) for g in gens)


def test_room_rumble_is_not_noise_or_tone(tmp):
    """On the station an empty E.A.R.S. read 89 dB unweighted: building rumble, not audible noise."""
    station(tmp)
    recordings(tmp)
    loud_hvac = mix(rumble(80.0), hiss(30.0))
    write_wav(tmp / "ruido.wav", loud_hvac, loud_hvac)
    write_wav(tmp / "golden_l.wav", mix(tone(amplitude_for_spl(81.0, "L")), rumble(80.0)), rumble(80.0))
    write_wav(tmp / "golden_r.wav", rumble(80.0), mix(tone(amplitude_for_spl(81.0, "R")), rumble(80.0)))
    code, out = attempt()
    assert code == 0, out
    row = record_rows()[0]
    assert float(row["Ruido L (dBA)"]) < 45
    assert abs(float(row["SPL Golden L (dB SPL)"]) - 81.0) <= 0.3, row
    assert abs(float(row["SPL Golden R (dB SPL)"]) - 81.0) <= 0.3, row


def test_silent_golden_unit_is_reported_as_such(tmp):
    station(tmp)
    recordings(tmp)
    write_wav(tmp / "golden_l.wav", hiss(30.0), hiss(30.0))     # tone never reached the E.A.R.S.
    code, out = attempt()
    assert code == 1 and "Golden L: no se detecto el tono de 1 kHz" in out, out
    assert "Golden R: no se detecto" not in out


def test_old_record_layout_is_set_aside(tmp):
    station(tmp)
    recordings(tmp)
    (tmp / ct.RECORD_FILE).write_text("Fecha,Ruido L (dB SPL)\n2026-12-07,89.1\n", encoding="utf-8-sig")
    assert attempt()[0] == 0
    assert list(record_rows()[0]) == ct.RECORD_FIELDS
    old = list(tmp.glob("registro_calibracion_anterior_*.csv"))
    assert len(old) == 1 and "89.1" in old[0].read_text(encoding="utf-8-sig")


def test_info_gives_the_form_what_it_shows(tmp):
    station(tmp)
    code, out = run("--info")
    info = json.loads(out)
    assert code == 0
    assert info["golden_volume_pct"] == 60 and info["turno"] == "1" and info["ears_serial"] == "860-2747"
    assert info["golden_tono_dbfs"] == ct.DEFAULT_GOLDEN_TONE_DBFS


def test_noisy_room_says_where_the_noise_comes_from(tmp):
    """Station 2026-12-08: empty E.A.R.S. read ~60 dBA with almost nothing at 1 kHz."""
    station(tmp)
    recordings(tmp)
    hum = mix(rumble(85.0, hz=60.0), hiss(20.0))
    write_wav(tmp / "ruido.wav", hum, hum)
    code, out = attempt()
    assert code == 1 and "FALLA CHECK 1" in out, out
    assert "ruido L dominado por 63 Hz: baja frecuencia" in out, out
    assert "por octava (dBA)" in out


def test_quiet_room_skips_the_noise_breakdown(tmp):
    station(tmp)
    recordings(tmp)
    code, out = attempt()
    assert code == 0 and "por octava" not in out and "centrar" not in out, out


def test_loud_golden_gets_the_tone_level_that_centres_it(tmp):
    """Station 2026-12-08: Golden read 94.8 / 91.5 at 50 % volume and -6 dBFS tone."""
    station(tmp)
    recordings(tmp, golden_l=94.8, golden_r=91.6)
    code, out = attempt()
    assert code == 1
    assert "golden_tono_dbfs = -18.2 (ahora -6)" in out, out
    station(tmp, golden_tono_dbfs=-2.0)
    recordings(tmp, golden_l=70.0, golden_r=70.0)
    out = attempt()[1]
    assert "faltan +11.0 dB: ajuste golden_volume_pct" in out, out


def test_silent_ears_is_named_and_never_passes_check_1(tmp):
    """Station 2026-12-09: a newly connected E.A.R.S. gave digital silence, and CHECK 1 read 22 dBA "OK"."""
    station(tmp)
    for name in ("ruido.wav", "golden_l.wav", "golden_r.wav"):
        write_wav(tmp / name, silence, silence)
    code, out = attempt()
    assert code == 1 and "FALLA CHECK 1" in out, out
    assert "El E.A.R.S. no esta grabando" in out and "Golden L: no se detecto" not in out, out


def test_windows_recording_level_must_be_full(tmp):
    station(tmp)
    recordings(tmp)
    assert attempt("--nivel-entrada", "100")[0] == 0
    code, out = attempt("--nivel-entrada", "4")
    assert code == 1 and "nivel de grabacion del E.A.R.S. en 4%" in out, out
    code, out = attempt("--nivel-entrada", "-1")
    assert code == 1 and "E.A.R.S. silenciado" in out, out


def mono_copy(path):
    """What WinMM hands over from a mono endpoint opened as stereo: the one channel twice."""
    with wave.open(str(path), "rb") as wf:
        params, frames = wf.getparams(), wf.readframes(wf.getnframes())
    out = bytearray()
    for i in range(0, len(frames), 4):
        out += frames[i:i + 2] * 2
    with wave.open(str(path), "wb") as wf:
        wf.setparams(params)
        wf.writeframes(bytes(out))


def test_mono_ears_input_fails_and_says_how_to_fix_it(tmp):
    """Windows offers the E.A.R.S. in mono too; then L and R are one signal and CHECK 4 means nothing."""
    station(tmp)
    recordings(tmp)
    for name in ("ruido.wav", "golden_l.wav", "golden_r.wav"):
        mono_copy(tmp / name)
    code, out = attempt()
    assert code == 1 and "graba en mono" in out and "2 canales" in out, out
    assert "FALLA CHECK 4" in out, out
    assert ct.same_signal([0.0] * 48000, [0.0] * 48000) is False, "digital silence is not proof of mono"


def main():
    tests = [(n, f) for n, f in sorted(globals().items()) if n.startswith("test_")]
    ct.windows_device_ids = lambda: []      # never ask the real Windows while testing
    failed = 0
    home = os.getcwd()
    for name, fn in tests:
        with tempfile.TemporaryDirectory() as d:
            try:
                fn(Path(d))
                print(f"PASS {name}")
            except Exception:
                failed += 1
                print(f"FAIL {name}")
                traceback.print_exc()
            finally:
                os.chdir(home)
    print(f"\n{len(tests) - failed} passed, {failed} failed")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
