#!/usr/bin/env python3
"""
Smoke and contract tests for the result pipeline:
  C# apps -> files -> run.bat -> getFinalResults.py -> converter.py -> XML

Run: python3 scripts/test_pipeline.py
Set REQUIRE_ALL=1 (CI does) to turn skipped checks into failures.
"""
import http.server
import json
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import wave
import xml.etree.ElementTree as ET
from pathlib import Path

SCRIPTS = Path(__file__).resolve().parent
REPO = SCRIPTS.parent
sys.path.insert(0, str(SCRIPTS))

import converter  # noqa: E402
import getFinalResults  # noqa: E402

RUN_BAT = REPO / "batch" / "run.bat"
APP = REPO / "apps" / "FunctionalButtonTest"
GOLDEN = REPO / "tests" / "fixtures" / "Prueba_golden.txt"
NS = {"ns0": "http://winit/webservices/"}

BT_ROWS = list(getFinalResults.BT_FIELDS)


class Skip(Exception):
    pass


# ── helpers ──────────────────────────────────────────────────────────────

def button_report(rows, device="Momentum 4", mac="AA:BB:CC:DD:EE:FF"):
    """Prueba_*.txt as TestSession.BuildReportText writes it (layout pinned by the golden test)."""
    golden = GOLDEN.read_text(encoding="utf-8-sig").splitlines()
    head = [f"Dispositivo : {device}", f"MAC         : {mac}"] + golden[2:7]
    body = []
    for name, res in rows:
        time = "—" if res == "N/A" else ("--:--:--" if res == "PEND" else "10:00:01")
        body.append(f"  {name:<32} {res:<10} {time}")
    tail = [l for l in golden[7:] if not l.strip().startswith(tuple(BT_ROWS))]
    return "﻿" + "\n".join(head + body + tail) + "\n"


def all_rows(value="PASS", **overrides):
    return [(n, overrides.get(getFinalResults.BT_FIELDS[n], value)) for n in BT_ROWS]


def results_json(left=-20.0, right=-20.5, left_peak=-3.0, right_peak=-3.5, signal=True):
    data = {"measurements": [
        {"channel": "Left", "dbfs": left, "peak_dbfs": left_peak},
        {"channel": "Right", "dbfs": right, "peak_dbfs": right_peak},
    ], "signal_reason": ""}
    if signal is not None:
        data["signal_present"] = signal
    return json.dumps(data)


def run_station(tmp, files, args=("--some",), env=None):
    """Write the per-unit files, run both scripts as run.bat does, return (rc, data, xml_result)."""
    work = Path(tempfile.mkdtemp(dir=tmp))
    for name, content in files.items():
        (work / name).write_text(content, encoding="utf-8")
    env = {**os.environ, **(env or {})}
    gfr = subprocess.run([sys.executable, "-I", str(SCRIPTS / "getFinalResults.py"), *args],
                         cwd=work, capture_output=True, text=True, env=env)
    if gfr.returncode != 0:
        return gfr.returncode, None, None
    data = json.loads((work / "final_results.json").read_text())
    conv = subprocess.run([sys.executable, "-I", str(SCRIPTS / "converter.py"), "--no-upload"],
                          cwd=work, capture_output=True, text=True, env=env)
    assert conv.returncode == 0, conv.stderr
    root = ET.fromstring((work / "final_results_converted.xml").read_text(encoding="utf-8"))
    return 0, data, root.find("./ns0:xDoc/record/Result", NS).text


def unit(rows=None, hearing="True", serial="0364031120", device="Momentum 4", **extra):
    files = {"serial.txt": serial, "hearingPassResults.txt": hearing,
             "Prueba_Momentum 4_20261207_1000.txt": button_report(rows or all_rows(), device=device)}
    files.update(extra)
    return {k: v for k, v in files.items() if v is not None}


def find_powershell():
    for exe in ("powershell", "pwsh", str(Path.home() / ".dotnet" / "tools" / "pwsh")):
        path = shutil.which(exe) or (exe if Path(exe).exists() else None)
        if path:
            return path
    raise Skip("PowerShell not installed")


def run_ps(command, cwd=None, env=None):
    out = subprocess.run([find_powershell(), "-NoProfile", "-Command", command], cwd=cwd,
                         env={**os.environ, **(env or {})}, capture_output=True, text=True)
    assert out.returncode == 0, out.stderr
    return out.stdout.strip()


def bat_text():
    return RUN_BAT.read_bytes().decode("utf-8")


def bat_powershell(target_var):
    """The -Command text of the run.bat line that sets target_var."""
    for line in bat_text().splitlines():
        if f'set "{target_var}=' in line and "powershell" in line:
            return re.search(r'-Command "(.*)"[`\']\)', line).group(1)
    raise AssertionError(f"no powershell line sets {target_var}")


def cs_source(name):
    return (APP / name).read_text(encoding="utf-8-sig")


def cs_method(source, signature):
    start = source.index(signature)
    return source[start:source.index("\n        }", start)]


# ── contracts between the C# app and the Python parser ───────────────────

BUILD_RECORDS = "static List<TestRecord> BuildRecords("


def test_report_rows_match_csharp(_):
    body = cs_method(cs_source("TestSession.cs"), BUILD_RECORDS)
    assert re.findall(r'Name\s*=\s*"([^"]+)"', body) == BT_ROWS


def test_step_order_matches_record_order(_):
    # Step N writes into the N-th applicable record, so both lists must keep the same order.
    records = re.findall(r"p\.Has(\w+)", cs_method(cs_source("TestSession.cs"), BUILD_RECORDS))
    steps = re.findall(r"profile\.Has(\w+)",
                       cs_method(cs_source("TestStepManager.cs"), "static List<Func<TestPanel>> BuildSteps("))
    assert len(records) == 6 and records == steps, (records, steps)


def test_report_tokens_match_csharp(_):
    body = cs_method(cs_source("TestSession.cs"), "public string BuildReportText(")
    assert set(re.findall(r'"(PASS|FAIL|N/A|PEND)"', body)) == set(getFinalResults.BT_RESULT_TOKENS)


def test_golden_report_parses(_):
    res = getFinalResults.parse_bluetooth_results(str(GOLDEN))
    assert res == {"bluetooth": "PASS", "play_pausa": "FAIL", "anterior": "N/A",
                   "siguiente": "N/A", "subir_volumen": "PASS", "bajar_volumen": "PEND"}, res


def test_subtest_ids_never_move(_):
    # TestIDNumber = position. The backend keys on it: append only, never reorder.
    assert converter.SUBTESTS == [
        "distorsion", "left_dbfs", "left_peak", "right_dbfs", "right_peak",
        "balance", "volume", "clipping", "bluetooth", "play_pausa",
        "anterior", "siguiente", "subir_volumen", "bajar_volumen", "resultado_mic",
        "deteccion_senal", "audio_fail"]


def test_xml_is_valid_and_escaped(_):
    xml = converter.pretty_with_ns(converter.build_xml(
        {"serial": "0012345678", "distorsion": "PASS", "Username": "A&B <x>"}))
    root = ET.fromstring(xml)
    rec = root.find("./ns0:xDoc/record", NS)
    assert rec.find("SerialNumber").text == "0012345678"
    assert rec.find("Username").text == "A&B <x>"
    # Wire format as uploaded today: empty tags stay unprefixed (see README).
    assert root.find("dbType") is not None and root.find("accesstoken") is not None


# ── full station runs (real scripts, real files) ─────────────────────────

def test_station_good_unit_passes(tmp):
    rc, data, result = run_station(tmp, unit())
    assert (rc, result) == (0, "PASS"), data


def test_station_any_button_fail_fails(tmp):
    for field in getFinalResults.BT_FIELDS.values():
        _, data, result = run_station(tmp, unit(all_rows(**{field: "FAIL"})))
        assert result == "FAIL" and data[field] == "FAIL", field


def test_station_unfinished_button_fails(tmp):
    _, _, result = run_station(tmp, unit(all_rows(bajar_volumen="PEND")))
    assert result == "FAIL"


def test_station_not_applicable_buttons_pass(tmp):
    _, _, result = run_station(tmp, unit(all_rows(anterior="N/A", siguiente="N/A")))
    assert result == "PASS"


def test_station_hearing_verdicts(tmp):
    for hearing, expected in [("True", "PASS"), ("True\r\n", "PASS"), ("﻿True", "PASS"),
                              ("False", "FAIL"), ("", "FAIL"), ("garbage", "FAIL"), (None, "FAIL")]:
        _, data, result = run_station(tmp, unit(hearing=hearing))
        assert result == expected, (repr(hearing), data)


def test_station_missing_button_report_fails(tmp):
    files = unit()
    del files["Prueba_Momentum 4_20261207_1000.txt"]
    _, _, result = run_station(tmp, files)
    assert result == "FAIL"


def test_station_serial(tmp):
    for serial in (None, "", "  \r\n"):
        rc, _, _ = run_station(tmp, unit(serial=serial))
        assert rc == 1, repr(serial)
    _, data, _ = run_station(tmp, unit(serial="0012345678\r\n"))
    assert data["serial"] == "0012345678"


def test_station_levels(tmp):
    req = ("--some", "--require-levels")
    cases = [
        (results_json(), req, "PASS"),
        (results_json(left=-20, right=-25), req, "FAIL"),             # 5 dB imbalance
        (results_json(left_peak=0.5), req, "FAIL"),                   # peak over 0 dBFS
        (results_json(right_peak=-0.05), req, "FAIL"),                # within 0.1 dB of full scale
        (results_json(left_peak=-0.2, right_peak=-0.2), req, "PASS"),
        (results_json(left=-120, right=-120, left_peak=-120, right_peak=-120), req, "FAIL"),  # E.A.R.S. dead
        (results_json(left=-120, right=-119, left_peak=-110, right_peak=-110), req, "FAIL"),  # balanced but dead
        (results_json(right=-100), req, "FAIL"),                      # one channel dead
        (json.dumps({"measurements": [{"channel": "Left", "dbfs": -20, "peak_dbfs": -3}]}), req, "FAIL"),
        (results_json(signal=False), req, "FAIL"),                    # operator confirmed: no audio
        (results_json(signal=None), req, "FAIL"),                     # old file without the flag
        (None, req, "FAIL"),                                          # LevelTest required, no data
        (None, ("--some",), "PASS"),                                  # model without LevelTest
    ]
    for rj, args, expected in cases:
        _, data, result = run_station(tmp, unit(**{"results.json": rj}), args)
        assert result == expected, (rj, args, data)
        if rj or "--require-levels" in args:
            assert data["volume"] == "N/A"


def test_station_balance_limit_per_model(tmp):
    """Balance fails at 2.1 dB for HD/IE (and a report without a model name), 3.6 dB for every other model."""
    req = ("--some", "--require-levels")
    for device, diff, expected in [
        ("HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2", 2.0, "PASS"),
        ("HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2", 2.01, "PASS"),
        ("HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2", 2.09, "PASS"),
        ("HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2", 2.1, "FAIL"),
        ("HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2", 2.5, "FAIL"),
        ("IE 200 / 600 / 900", 2.5, "FAIL"),
        ("Headphones (HD 400U)", 2.5, "FAIL"),
        ("", 2.5, "FAIL"),
        ("Momentum 4", 2.5, "PASS"),
        ("Momentum 4", 3.0, "PASS"),
        ("Momentum 4", 3.5, "PASS"),
        ("Momentum 4", 3.51, "PASS"),
        ("Momentum 4", 3.59, "PASS"),
        ("Momentum 4", 3.6, "FAIL"),
        ("HDR 175", 2.5, "PASS"),
        ("RS 195", 3.5, "PASS"),
        ("RS 195", 4.0, "FAIL"),
    ]:
        files = unit(device=device, **{"results.json": results_json(left=-20, right=-20 - diff)})
        _, data, result = run_station(tmp, files, req)
        assert result == expected, (device, diff, data)


def test_station_from_recording(tmp):
    """WAV -> db_chart.py -> getFinalResults.py -> XML, as LevelTest and run.bat chain them."""
    sine = lambda amp: (lambda i, c: amp * math.sin(2 * math.pi * 440 * i / 44100))
    clipped = lambda i, c: max(-1.0, min(1.0, 3 * math.sin(2 * math.pi * 440 * i / 44100)))
    for name, fn, expected in [("normal", sine(0.1), "PASS"), ("silent", lambda i, c: 0.0, "FAIL"),
                               ("clipped", clipped, "FAIL")]:
        wav, js = tmp / f"{name}.wav", tmp / f"{name}.json"
        write_wav(wav, 2, 2, fn)
        subprocess.run([sys.executable, "-I", str(SCRIPTS / "db_chart.py"), "--input", str(wav),
                        "--json-out", str(js)], check=True, capture_output=True)
        _, data, result = run_station(tmp, unit(**{"results.json": js.read_text()}), ("--some", "--require-levels"))
        assert result == expected, (name, data)


def test_station_microphone(tmp):
    for value, expected in [("PASÓ", "PASS"), ("FALLÓ", "FAIL"), ("N/A", "PASS"), ("No definido", "FAIL")]:
        report = f"﻿╔══╗\n  Resultado       : {value}\n  Fecha y hora    : 07/12/2026\n"
        _, data, result = run_station(tmp, unit(**{"MicroTest_20261207_100000.txt": report}),
                                      ("--some", "--require-mic"))
        assert result == expected, (value, data)
    _, _, result = run_station(tmp, unit(), ("--some", "--require-mic"))
    assert result == "FAIL"


def test_audiotest_rs_verdict_needs_every_input(_):
    src = (REPO / "apps/pruebasAudifonos/AudioTest/AudioTest/Form1.cs").read_text(encoding="utf-8-sig")
    rs_end = src[src.index("SaveConnectionSummary();", src.index("TryAddModesTest())")):]
    assert "bool allPassed = connectionResults.All(r => r.passed);" in rs_end
    assert re.search(r'WriteAllText\("hearingPassResults\.txt", allPassed\.ToString\(\)\)', rs_end)


LEVELTEST = REPO / "apps/pruebasAudifonos/LevelTest/HeadPhoneTest2/Form1.cs"
LEVELTEST_RESULTS = LEVELTEST.with_name("ResultsView.cs")


def test_leveltest_thresholds_match_python(_):
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    const = lambda name: float(re.search(rf"{name} = (-?[\d.]+);", src).group(1))
    assert const("ClipPeakDbfs") == getFinalResults.CLIPPING_THRESHOLD
    assert const("DeadChannelDbfs") == getFinalResults.DEAD_CHANNEL_DBFS
    assert const("BalanceDbHdIe") == getFinalResults.BALANCE_DB_HD_IE
    assert const("BalanceDbOther") == getFinalResults.BALANCE_DB_OTHER
    assert "level_diff < BalanceLimitDb" in src and '"(HD|IE)[0-9]"' in src


def test_leveltest_measures_with_the_chosen_devices(_):
    """The dropdowns used to be ignored: recording took input 0, playback the Windows default."""
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    assert "waveIn.DeviceNumber = inputIndex;" in cs_method(src, "void startRecording()")
    assert "new WaveOutEvent { DeviceNumber = outputIndex }" in src
    assert "SetDeviceVolume(levelVolume, outputName)" in src
    load_out = cs_method(src, "private void LoadOutputDevices()")
    assert "MOMENTUM" not in load_out and "Bluetooth" not in load_out
    start = cs_method(src, "private void btnNext_Click(")
    assert start.index("comboBoxOut.SelectedIndex < 0") < start.index("outputIndex = comboBoxOut.SelectedIndex")


def test_leveltest_bench_problems_record_no_verdict(_):
    """Dead E.A.R.S., clipping and room noise are bench problems: results.json is discarded."""
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    flow = cs_method(src, "void stopActions(")
    show = flow.index("ShowResultsScreen(NoSignalWarning())")
    for guard in ("DeadChannels(level_left, level_right)", "peak >= ClipPeakDbfs", "signal_present != true"):
        at = flow.index(guard)
        assert at < show and "DiscardAndRepeat(" in flow[at:show], guard
    # Room noise only becomes a unit FAIL after the operator confirms it on the second try.
    assert "noSignalStrikes >= 2" in flow and "MessageBoxButtons.YesNo" in flow
    assert "DiscardAndRepeat(" in flow[flow.index("catch (Exception ex)"):]
    discard = cs_method(src, "private void DiscardAndRepeat(")
    # No verdict file, but the operator still sees what was measured and why; Next stays locked.
    assert 'File.Delete("results.json")' in discard and "ShowResultsScreen(" in discard
    assert "btnNext.Enabled = false;" in discard and "activateButtons" not in discard


def test_audiotest_volume_goes_to_the_chosen_output(_):
    src = (REPO / "apps/pruebasAudifonos/AudioTest/AudioTest/Form1.cs").read_text(encoding="utf-8-sig")
    assert "SetPlaybackVolume(100)" not in src
    assert 'GetEnvironmentVariable("AUDIO_VOLUME")' in src and "SetPlaybackVolume(volume, headphonesName)" in src
    helper = (REPO / "tools/VolumeHelper/Program.cs").read_text(encoding="utf-8-sig")
    assert "StartsWith(deviceName, StringComparison.OrdinalIgnoreCase)" in helper and "return 1;" in helper


def test_jack_model_is_never_preselected(_):
    src = cs_source("DeviceSelectForm.cs")
    assert "comboJackModel.SelectedIndex = 0" not in src
    assert "jackOk = !isJack || (comboJackModel.SelectedItem != null)" in src
    assert "ConfirmBluetoothModel(dev.Name)" in cs_method(src, "private void TryStart()")


def test_audiotest_bench_errors_record_no_verdict(_):
    src = (REPO / "apps/pruebasAudifonos/AudioTest/AudioTest/Form1.cs").read_text(encoding="utf-8-sig")
    for marker in ("No se detectaron dispositivos de audio", "Error al iniciar audio/grabacion"):
        branch = src[src.index(marker):]
        branch = branch[:branch.index("return;")]
        assert "benchError = true;" in branch and "hearingPassResults" not in branch, marker
    assert "!benchError && !File.Exists(\"hearingPassResults.txt\")" in src


def converter_cli(work, endpoint, *args):
    return subprocess.run([sys.executable, "-I", str(SCRIPTS / "converter.py"), *args], cwd=work,
                          env={**os.environ, "AZURE_API_ENDPOINT": endpoint}, capture_output=True, text=True)


def serve(codes, received):
    """Local API that answers each POST with the next status code in codes."""
    class Api(http.server.BaseHTTPRequestHandler):
        def do_POST(self):
            received.append(self.rfile.read(int(self.headers["Content-Length"])))
            code = codes.pop(0) if codes else 200
            self.send_response(code)
            self.end_headers()
            self.wfile.write(b"<ok/>" if code == 200 else b"bad record")

        def log_message(self, *_):
            pass

    server = http.server.HTTPServer(("127.0.0.1", 0), Api)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server, f"http://127.0.0.1:{server.server_port}/api"


def test_converter_upload_failure_is_kept_and_retried(tmp):
    received = []
    (tmp / "final_results.json").write_text(json.dumps({"serial": "0364031120", "distorsion": "PASS"}))
    down = converter_cli(tmp, "http://127.0.0.1:9/api")
    pending = list((tmp / "pendientes").glob("0364031120_*.xml"))
    assert down.returncode == 1 and len(pending) == 1, down.stdout

    server, url = serve([503], received)
    try:
        busy = converter_cli(tmp, url, "--retry-pending")
        assert busy.returncode == 1 and pending[0].exists(), busy.stdout   # 5xx: keep retrying
        retry = converter_cli(tmp, url, "--retry-pending")
        assert retry.returncode == 0 and not pending[0].exists(), retry.stdout
        assert b"<SerialNumber>0364031120</SerialNumber>" in received[0]
        assert converter_cli(tmp, url).returncode == 0
        assert len(received) == 3
    finally:
        server.shutdown()
    log = (tmp / "subidas.log").read_text(encoding="utf-8")
    assert "HTTP 503 bad record" in log and "HTTP 200 <ok/>" in log


def test_converter_retry_stops_at_the_first_server_error(tmp):
    """Plus down: one try, not one timeout per pending record, so the station is not blocked."""
    pending = tmp / "pendientes"
    pending.mkdir()
    for n in range(3):
        (pending / f"036403112{n}_20261210_080000.xml").write_text("<x/>", encoding="utf-8")
    received = []
    server, url = serve([503, 503, 503], received)
    try:
        result = converter_cli(tmp, url, "--retry-pending")
    finally:
        server.shutdown()
    assert result.returncode == 1 and len(received) == 1, result.stdout
    assert len(list(pending.glob("*.xml"))) == 3 and "3 resultado(s) quedan" in result.stdout


def test_converter_without_plus_shows_payload_and_keeps_it(tmp):
    (tmp / "final_results.json").write_text(json.dumps({"serial": "0364031120", "distorsion": "PASS"}))
    off = converter_cli(tmp, "")
    pending = list((tmp / "pendientes").glob("0364031120_*.xml"))
    assert off.returncode == 3 and len(pending) == 1, off.stdout
    assert "<SerialNumber>0364031120</SerialNumber>" in off.stdout and "Respuesta que se espera" in off.stdout
    retry = converter_cli(tmp, "", "--retry-pending")
    assert retry.returncode == 1 and pending[0].exists() and "Sin conexion a Plus: 1" in retry.stdout


def test_converter_rejected_record_is_set_aside(tmp):
    """A 400 can't succeed on resend: keep the XML, stop retrying, exit 2 for run.bat."""
    received = []
    (tmp / "final_results.json").write_text(json.dumps({"serial": "0364031120", "distorsion": "PASS"}))
    server, url = serve([400, 401, 400], received)
    try:
        first = converter_cli(tmp, url)
        rejected = list((tmp / "pendientes" / "rechazados").glob("0364031120_*.xml"))
        assert first.returncode == 2 and len(rejected) == 1, first.stdout
        assert not list((tmp / "pendientes").glob("*.xml"))

        auth = converter_cli(tmp, url)                 # 401 = station problem, stays pending
        assert auth.returncode == 1 and len(list((tmp / "pendientes").glob("*.xml"))) == 1
        moved = converter_cli(tmp, url, "--retry-pending")
        assert moved.returncode == 0 and not list((tmp / "pendientes").glob("*.xml")), moved.stdout
        assert len(list((tmp / "pendientes" / "rechazados").glob("*.xml"))) == 2
    finally:
        server.shutdown()


# ── run.bat ──────────────────────────────────────────────────────────────

def test_run_bat_uses_crlf(_):
    raw = RUN_BAT.read_bytes()
    assert raw.count(b"\n") == raw.count(b"\r\n"), "LF-only lines break labels and goto in cmd"


def test_run_bat_labels_exist(_):
    text = bat_text()
    labels = {m.lower() for m in re.findall(r"^:(\w+)", text, re.M)}
    targets = re.findall(r"\b(?:goto|call)\s+:?(\w+)", text, re.I)
    missing = {t for t in targets if t.lower() not in labels | {"eof"}}
    assert not missing, missing


def test_run_bat_echo_parens_escaped_in_blocks(_):
    depth, bad = 0, []
    for n, line in enumerate(bat_text().splitlines(), 1):
        s = line.strip()
        if depth > 0 and re.match(r"(echo|rem)\b", s, re.I) and re.search(r"(?<!\^)\)", s):
            bad.append(n)
        if s.startswith(")"):
            depth -= 1
        if s.endswith("("):
            depth += 1
    assert depth == 0 and not bad, ("unbalanced blocks" if depth else f"unescaped ')' on lines {bad}")


def test_run_bat_cleans_every_result_file(_):
    clean = next(l for l in bat_text().splitlines() if l.startswith("del /q Prueba_"))
    for pattern in ("Prueba_*", "results.json", "MicroTest_*", "hearingPass*", "final_results*", "tiempo*"):
        assert pattern in clean, pattern
    assert re.search(r"del /q serial\*", bat_text())


def test_run_bat_every_stop_is_visible(_):
    text = bat_text().replace("\r\n", "\n")
    assert text.count("Max retries exceeded\nset \"ABORT_CODE=") == 4
    abort = text[text.index("\n:ABORT\n"):]
    assert "pause" in abort and "exit /b %ABORT_CODE%" in abort
    main = text[:text.index("\n:ABORT\n")]
    for m in re.finditer(r"exit /b ([1-9])", main):
        before = main[:m.start()].rstrip().splitlines()[-3:]
        assert any(l.strip() == "popd" for l in before) and any("pause" in l for l in main[:m.start()].splitlines()[-4:]), m.group(0)


def test_run_bat_calibration_leaves_no_results(_):
    text = bat_text()
    block = text[text.index('set "CALIBRATION=1"'):text.index('set "ABORT_CODE=8"')]
    assert block.index("LevelTest.exe") < block.index("del /q results.json")


def test_run_bat_releases_the_station_per_shift(_):
    """Only calibracion_turno.py decides; a calibration that does not pass stops the run."""
    text = bat_text()
    gate = re.search(r'python "%ROOT%scripts\\calibracion_turno\.py" --estado\s+if errorlevel 1 \(', text)
    assert gate, "the shift check must run before any unit is tested"
    assert gate.start() < text.index('start /wait "" "%APP_DIR%BluetoothHeadphoneTest.exe"')
    after = text[text.index('set "CALIBRATION="'):]
    assert re.match(r'set "CALIBRATION="\s+del /q results\.json recorded\* resultado\.png >nul 2>&1\s+'
                    r'python "%ROOT%scripts\\calibracion_turno\.py" --estado\s+if errorlevel 1 \(.*?'
                    r'set "ABORT_CODE=8"\s+goto ABORT', after, re.S)
    assert "CALDATE" not in text, "the old once-a-day check must be gone"


def test_oba_skips_refurbish_tool_and_bluetooth_script(_):
    """OBA connects Bluetooth by hand and has no RefurbishTool; the production station keeps both."""
    bat = bat_text().replace("\r\n", "\n")
    refurbish = bat[bat.index('if defined ESTACION_OBA (\n    echo Estacion OBA: sin RefurbishTool.'):]
    assert refurbish.index("sin RefurbishTool") < refurbish.index('start /wait "" "%REFURBISH_TOOL%"')
    ps1_calls = [l.strip() for l in bat.splitlines() if "show_bluetooth.ps1" in l and not l.lstrip().startswith("::")]
    assert ps1_calls, "production still connects/disconnects with the script"
    connect = bat[bat.index("if not defined ESTACION_OBA (\n    powershell -NoProfile -Command \"Unblock-File"):]
    assert "-Mode connect" in connect[:connect.index("\n)")]
    assert any(l.startswith("if not defined ESTACION_OBA powershell") and "-Mode disconnect" in l for l in ps1_calls)
    build = (REPO / "batch/build-all.bat").read_text(encoding="utf-8").replace("\r\n", "\n")
    assert 'if defined OBA (\n    del /q "%BIN_DIR%\\show_bluetooth.ps1"' in build


def test_microtest_never_copies_the_report_onto_itself(_):
    """BaseDirectory ends in '\\' and CurrentDirectory does not: same folder must not mean 'copy'."""
    src = (REPO / "apps/MicroTestCloud/MicroTestCloud/Form1.cs").read_text(encoding="utf-8-sig")
    copies = [m.start() for m in re.finditer(r"File\.Copy\(txtPath, currentTxtPath", src)]
    assert len(copies) == 2
    for at in copies:
        assert "if (!ReportPaths.SameFolder(baseDir, currentDir))" in src[at - 200:at]
    assert "Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))" in src
    assert "_reportGenerated |= formResultado.ReportSaved;" in src, "the close fallback must not overwrite the full report"


def test_oba_station_runs_everything_without_calibration(_):
    """build-all.bat oba: same programs, every test on every model, no shift gate, nothing sent to Plus."""
    text = bat_text().replace("\r\n", "\n")
    marker = text.index('if exist "%ROOT%estacion_oba.txt" (')
    assert marker < text.index("if not defined RUN_MICROPHONE"), "OBA must turn the mic on before the default"
    block = text[marker:text.index(")", marker)]
    assert 'set "ESTACION_OBA=1"' in block and 'set "RUN_MICROPHONE=1"' in block
    # No shift calibration.
    assert text.index("goto AFTER_CALIBRATION") < text.index('python "%ROOT%scripts\\calibracion_turno.py" --estado')
    assert text.index("\n:AFTER_CALIBRATION\n") < text.index('start /wait "" "%APP_DIR%BluetoothHeadphoneTest.exe"')
    # Levels on every model, after the production HD/IE rule.
    assert text.index('if defined ESTACION_OBA set "RUN_LEVEL=1"') > text.index('if /i "!LEVEL_MATCH!"=="YES" set "RUN_LEVEL=1"')
    # Nothing reaches converter.py: no retry of pending uploads, no upload; the result is kept locally.
    assert text.count('python "%ROOT%scripts\\converter.py"') == 2
    assert re.search(r'if not defined ESTACION_OBA if exist pendientes\\\*\.xml \(\n[^\n]*\n'
                     r'    python "%ROOT%scripts\\converter\.py" --retry-pending', text)
    upload = text.index('python "%ROOT%scripts\\converter.py"\nset "UPLOAD_RC')
    assert text.index("    goto CLEANUP_BLUETOOTH") < upload < text.index(":CLEANUP_BLUETOOTH")
    save = text[text.index("\n:save_oba_result\n"):]
    assert 'copy /Y final_results.json "!OBA_FILE!"' in save and "pause" in save
    build = (REPO / "batch" / "build-all.bat").read_text().replace("\r\n", "\n")
    assert 'set "BIN_DIR=%ROOT%bin-oba"' in build
    assert 'del /q "%BIN_DIR%\\estacion_oba.txt"' in build, "a normal station must never keep the OBA marker"
    assert build.count("call :publish ") == 6



def test_oba_ignores_a_full_scale_peak(tmp):
    """OBA: a 0 dBFS peak neither stops LevelTest nor fails the unit; production still fails it."""
    files = unit(**{"results.json": results_json(left_peak=0.0, right_peak=-1.0)})
    args = ("--some", "--require-levels")
    _, data, result = run_station(tmp, files, args, env={"ESTACION_OBA": "1"})
    assert data["clipping"] == "N/A" and result == "PASS", (data, result)
    _, data, result = run_station(tmp, files, args, env={"ESTACION_OBA": ""})
    assert data["clipping"] == "FAIL" and result == "FAIL", (data, result)
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    assert 'GetEnvironmentVariable("ESTACION_OBA") == "1"' in src
    assert "if (!IgnoreClipping && peak >= ClipPeakDbfs)" in src
    assert 'set "ESTACION_OBA=1"' in bat_text()



def test_loud_momentum_passes(tmp):
    """A loud non-HD/IE unit (L -2.63, R -3.76 dBFS) passes: volume is never judged, only the L-R balance."""
    files = unit(**{"results.json": results_json(left=-2.63, right=-3.76, left_peak=-0.5, right_peak=-1.0)})
    _, data, result = run_station(tmp, files, ("--some", "--require-levels"))
    assert result == "PASS" and data["balance"] == "PASS" and data["volume"] == "N/A", (data, result)
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    # Volume only shows the L/R levels; the L-R difference is judged by Balance.
    volume_card = src[src.index("private CardData VolumeCard()"):src.index("private CardData ClippingCard()")]
    assert "Verdict.Info" in volume_card and "Verdict.Fail" not in volume_card
    assert "demasiado alto" not in src and "muy bajo (no se escucha)" not in src


def test_leveltest_picks_the_tested_headphones_and_shows_every_warning(_):
    """Output 'Headphones (<model>)' from DEVICE_NAME wins over the remembered one; warnings are never cut off."""
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    load_out = cs_method(src, "private void LoadOutputDevices()")
    assert load_out.index('IndexOfModelOutput(Environment.GetEnvironmentVariable("DEVICE_NAME"))') \
        < load_out.index("RememberedDevices()")
    assert 'string tag = "(" + model.Trim() + ")";' in src, "a Hands-Free endpoint must not match"
    # Every text on the results screen is sized from its measured, word-wrapped height.
    view = LEVELTEST_RESULTS.read_text(encoding="utf-8-sig")
    assert view.count("TextFormatFlags.WordBreak") >= 2 and "FitWarning()" in view
    assert "NoSignalWarning()" in cs_method(src, "void stopActions(")


STATION_CSPROJS = [
    "apps/FunctionalButtonTest/BluetoothHeadphoneTest.csproj",
    "apps/MicroTestCloud/MicroTestCloud/MicroTestCloud.csproj",
    "apps/pruebasAudifonos/AskForSerial2/AskForSerial2/AskForSerial2.csproj",
    "apps/pruebasAudifonos/AudioTest/AudioTest/AudioTest.csproj",
    "apps/pruebasAudifonos/LevelTest/HeadPhoneTest2/HeadPhoneTest2.csproj",
]


def test_every_station_app_uses_the_one_theme(_):
    """All 5 apps compile apps/Shared/StationTheme.cs; the palette hex lives only there."""
    for rel in STATION_CSPROJS:
        proj = (REPO / rel).read_text(encoding="utf-8-sig")
        assert re.search(r'Compile Include="[.\\/]+Shared[\\/]StationTheme\.cs"', proj), rel
    theme = REPO / "apps/Shared/StationTheme.cs"
    stray = [str(f.relative_to(REPO)) for f in (REPO / "apps").rglob("*.cs")
             if f != theme and "/obj/" not in f.as_posix() and "/bin/" not in f.as_posix()
             and re.search(r"(?i)#0099BB|FromHtml\(", f.read_text(encoding="utf-8-sig", errors="replace"))]
    assert not stray, stray


def test_button_test_starts_testing_and_moves_on_by_itself(_):
    """No 'Listo' preparation step; an all-PASS summary closes itself, any FAIL waits."""
    manager = cs_source("TestStepManager.cs")
    assert "HeadphonesOnPanel" not in manager and "HeadphonesOnPanel" not in cs_source("TestPanels.cs")
    assert "ShowTest(1);" in cs_method(manager, "public bool Initialize(")
    show = cs_method(manager, "public void ShowTest(")
    assert "_steps[index - 1]()" in show and "index > _steps.Count" in show
    summary = cs_source("SummaryPanel.cs")
    assert re.search(r"if \(passed\)\s*StartAutoClose\(", summary), "auto-close only when everything passed"
    assert "AutoCloseSeconds = 3" in summary
    restart = summary[summary.index("btnNew.Click +="):]
    assert restart.index("StopAutoClose();") < restart.index("OnRestart?.Invoke"), "NUEVA PRUEBA cancels it"
    assert "StopAutoClose();" in cs_method(summary, "protected override void Dispose(")


def test_microtest_defaults_to_the_voice_track(_):
    """'Bocina (Pista)' plays PistaAudio/VozParaPruebaMicrofono.mp3 and is the default mode."""
    src = (REPO / "apps/MicroTestCloud/MicroTestCloud/Form1.cs").read_text(encoding="utf-8-sig")
    assert "private bool _modoBocina = true;" in src
    bocina = src[src.index("rbBocina = new RadioButton"):]
    voz = src[src.index("rbVoz = new RadioButton"):]
    assert "Checked = true," in bocina[:bocina.index("};")]
    assert "Checked = false," in voz[:voz.index("};")]


def test_leveltest_takes_about_30_seconds_and_unlocks_next_with_the_results(_):
    """The sweep skips its 5 s silent lead-in; Next waits for the results, not for a timer."""
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    play = cs_method(src, " playAudio(string audioTitle)")
    assert "audioFile.CurrentTime = SweepLeadIn;" in play
    assert "TimeSpan.FromSeconds(5)" in src
    assert "seconds2 = (int)Math.Ceiling((audioFile.TotalTime - audioFile.CurrentTime)" in play
    assert "activateButtons();" not in cs_method(src, "private void Timer_Tick(")
    flow = cs_method(src, "void stopActions(")
    assert flow.index("ShowResultsScreen(") < flow.index("activateButtons();")


def test_leveltest_green_means_the_same_as_the_record(_):
    """The green/red banner uses getFinalResults' rule; a discarded measurement shows no verdict."""
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    screen = cs_method(src, "private void ShowResultsScreen(")
    assert "level_diff < BalanceLimitDb && (IgnoreClipping || peak < ClipPeakDbfs) && signal_present == true" in screen
    assert "evaluated ? card : card with { Verdict = Verdict.Info }" in screen
    assert "evaluated: false" in cs_method(src, "private void DiscardAndRepeat(")
    view = LEVELTEST_RESULTS.read_text(encoding="utf-8")
    assert "Verdict.Pass => (StationTheme.SuccessMuted, StationTheme.Success" in view


def test_leveltest_never_hangs_and_always_shows_what_happened(_):
    """Every run ends on the results screen with the numbers or the error, and leaves a log."""
    src = LEVELTEST.read_text(encoding="utf-8-sig")
    # Audio that cannot play is reported, instead of waiting forever for its end.
    nxt = cs_method(src, "private void btnNext_Click(")
    assert "if (playError != null)" in nxt and "DiscardAndRepeat(" in nxt
    assert nxt.index("playAudio(") < nxt.index("timer.Start();"), "countdown starts after the sweep is playing"
    # The end of playback is not trusted blindly: the timer analyses anyway, only once.
    tick = cs_method(src, "private void Timer_Tick(")
    assert "WatchdogSeconds" in tick and "stopActions(" in tick and "btnCancel.Enabled = true;" in tick
    assert "if (analysisStarted)" in cs_method(src, "void stopActions(")
    # Python errors and hangs surface with their stderr.
    py = cs_method(src, "private string RunPythonScript(")
    assert "RedirectStandardError = true" in py and "WaitForExit(PythonTimeoutMs)" in py and "process.ExitCode != 0" in py
    assert 'DebugLogFile = "leveltest_debug.log"' in src and "Log(" in cs_method(src, "private void DiscardAndRepeat(")

def test_golden_calibration_on_demand(_):
    """calibracionGolden.bat runs the same calibration and reports the release like run.bat."""
    raw = (REPO / "batch" / "calibracionGolden.bat").read_bytes()
    assert raw.count(b"\n") == raw.count(b"\r\n"), "batch files need CRLF"
    text = raw.decode().replace("\r\n", "\n")
    assert text.startswith("@echo off\n")
    assert re.search(r'set "CALIBRATION=1"\nstart /wait "" "%ROOT%LevelTest\.exe"\nset "CALIBRATION="\n', text)
    assert re.search(r'python "%ROOT%scripts\\calibracion_turno\.py" --estado\nset "RC=%errorlevel%"', text)
    assert text.rstrip().endswith("exit /b %RC%")
    build = (REPO / "batch" / "build-all.bat").read_text().replace("\r\n", "\n")
    assert "--configurar" not in build, "building must not ask the station anything"
    assert 'copy /Y "%~dp0calibracionGolden.bat" "%BIN_DIR%\\"' in build


def test_build_ships_only_what_the_station_runs(_):
    """build-all.bat: apps find their files in bin, and nothing stale or developer-only ships."""
    raw = (REPO / "batch" / "build-all.bat").read_bytes()
    assert raw.count(b"\n") == raw.count(b"\r\n"), "batch files need CRLF"
    build = raw.decode().replace("\r\n", "\n")
    # IncludeAllContentForSelfExtract moves AppContext.BaseDirectory to %TEMP%\.net\...,
    # where the apps then miss VolumeHelper.exe and write reports nobody reads.
    assert "IncludeAllContentForSelfExtract" not in build
    assert "-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true" in build
    assert "serial.txt" not in build, "a leftover serial must never ship"
    assert re.search(r'robocopy "%ROOT%scripts" "%BIN_DIR%\\scripts" /E /XF test_\*\.py config\.example\.json /XD __pycache__', build)
    assert 'if not exist "%BIN_DIR%\\scripts\\config.json" copy /Y "%ROOT%scripts\\config.example.json"' in build
    example = json.loads((REPO / "scripts" / "config.example.json").read_text(encoding="utf-8"))
    assert "ears_serial" not in json.dumps(example), "the template must not pin one E.A.R.S. on every station"
    # Every project the build publishes exists, and every asset a project ships is in git.
    for csproj in re.findall(r'call :publish \S+\s+"%ROOT%([^"]+)"', build):
        path = REPO / csproj.replace("\\", "/")
        assert path.is_file(), csproj
        for asset in re.findall(r'(?:Content Include|None Update)="([^"]+)"', path.read_text(encoding="utf-8-sig")):
            assert (path.parent / asset.replace("\\", "/")).is_file(), f"{csproj}: {asset}"


CALIBRATION_FORM = REPO / "apps/pruebasAudifonos/LevelTest/HeadPhoneTest2/CalibrationForm.cs"


def test_calibration_form_only_records(_):
    """The form records at 48 kHz and hands everything to calibracion_turno.py."""
    import calibracion_turno
    src = CALIBRATION_FORM.read_text(encoding="utf-8-sig")
    assert int(re.search(r"SampleRate = (\d+);", src).group(1)) == calibracion_turno.SAMPLE_RATE
    assert "new WaveFormat(CalibrationForm.SampleRate, 16, 2)" in LEVELTEST.read_text(encoding="utf-8-sig")
    for arg in ("--ruido", "--golden-l", "--golden-r", "--empleado", "--comentarios", "--intento", "--entrada", "--frecuencia-os", "--info"):
        assert f'"{arg}"' in src, arg
    # Limits, the record and the release file belong to the script.
    assert '"calibracion.txt"' not in src and '"registro_calibracion' not in src
    assert re.search(r"failures >= 2\s*\?.*?Notifique al responsable", src, re.S)
    program = (LEVELTEST.parent / "Program.cs").read_text(encoding="utf-8-sig")
    assert 'GetEnvironmentVariable("CALIBRATION") == "1" ? new CalibrationForm() : new Form1()' in program


def test_run_bat_volume_belongs_to_the_apps(_):
    """AudioTest/LevelTest set the volume on the output they play to; run.bat only passes it."""
    text = bat_text()
    assert 'set "AUDIO_VOLUME=!VOLUME_PCT!"' in text and 'set "LEVEL_VOLUME=85"' in text
    calls = [l for l in text.splitlines() if "VolumeHelper.exe\" !" in l]
    assert calls == [], calls


def test_run_bat_reports_rejected_uploads(_):
    text = bat_text().replace("\r\n", "\n")
    assert re.search(r'python "%ROOT%scripts\\converter\.py"\nset "UPLOAD_RC=%errorlevel%"\n'
                     r'if "%UPLOAD_RC%"=="1" set "UPLOAD_FAILED=1"\nif "%UPLOAD_RC%"=="2" set "UPLOAD_FAILED=2"\n', text)
    # Offline (3) is a notice, any other unexpected code is a failed upload.
    assert 'if not "%UPLOAD_RC%"=="0" if not "%UPLOAD_RC%"=="3" if not defined UPLOAD_FAILED set "UPLOAD_FAILED=1"' in text
    assert re.search(r'if "%UPLOAD_FAILED%"=="2" \(.*?pause\s+popd\s+exit /b 9', text, re.S)
    assert "if exist pendientes\\rechazados\\*.xml" in text
    assert "PASSED" not in text.replace("[AUDIO] PASSED", "")


def test_run_bat_stops_on_python_errors(_):
    lines = [l.strip() for l in bat_text().splitlines()]
    for i, line in enumerate(lines):
        if line.startswith("python ") and "--retry-pending" not in line:
            assert lines[i + 1].startswith(("if errorlevel 1", 'set "UPLOAD_RC=%errorlevel%"')), line


def test_run_bat_requires_levels_when_leveltest_ran(_):
    text = bat_text()
    assert 'if "%RUN_LEVEL%"=="1" set "RESULT_ARGS=!RESULT_ARGS! --require-levels"' in text
    assert "getFinalResults.py\" !RESULT_ARGS!" in text


def test_run_bat_reads_name_and_mac_from_report(tmp):
    work = Path(tempfile.mkdtemp(dir=tmp))
    (work / "Prueba_HD 400U_20261207_1000.txt").write_text(
        button_report(all_rows(), device="Headphones (HD 400U)", mac="00:1B:66:0A:BC:DE"), encoding="utf-8")
    assert run_ps(bat_powershell("DEVICE_NAME"), cwd=work) == "Headphones (HD 400U)"
    assert run_ps(bat_powershell("DEVICE_MAC"), cwd=work) == "00:1B:66:0A:BC:DE"


def test_run_bat_powershell_has_no_syntax_errors(_):
    snippets = []
    for n, line in enumerate(bat_text().splitlines(), 1):
        m = (re.search(r'powershell[^"]*?-command "(.*?)"[\'`]\)', line, re.I)
             or re.search(r'powershell[^"]*?-command "(.*)"', line, re.I))
        if m:
            code = m.group(1).replace('\\"', '"').replace("%ROOT%", "C:\\bench\\")
            snippets.append({"line": n, "code": code})
    assert len(snippets) >= 9, len(snippets)   # all of run.bat's PowerShell lines are found
    script = (
        "$errs = @(); foreach ($s in ($env:SNIPPETS | ConvertFrom-Json)) {"
        " $e = $null; [void][System.Management.Automation.Language.Parser]::ParseInput($s.code, [ref]$null, [ref]$e);"
        " if ($e) { $errs += \"line $($s.line): $($e[0].Message)\" } };"
        " $f = $null; [void][System.Management.Automation.Language.Parser]::ParseFile($env:PS1, [ref]$null, [ref]$f);"
        " if ($f) { $errs += \"show_bluetooth.ps1: $($f[0].Message)\" }; $errs -join '; '")
    errors = run_ps(script, env={"SNIPPETS": json.dumps(snippets), "PS1": str(REPO / "show_bluetooth.ps1")})
    assert errors == "", errors


# Every model the app knows -> (LevelTest runs, RS volume 95%).
MODEL_ROUTING = {
    "Momentum 4": (False, False),
    "Momentum TW 4": (False, False),
    "Headphones (HD 400U)": (True, False),
    "ACCENTUM": (False, False),
    "ACCENTUM PLUS": (False, False),
    "HDB 630": (False, False),
    "HD 400U": (True, False),
    "HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2": (True, False),
    "HDR 175": (False, False),
    "RS 120-W": (False, True),
    "RS 195": (False, True),
    "RS 255 / RS 275": (False, True),
    "IE 200 / 600 / 900": (True, False),
}


def test_every_model_has_a_routing_decision(_):
    registry = cs_source("Deviceprofileregistry.cs")
    bt = registry[registry.index("_btProfiles = new()"):registry.index("JackModelNames")]
    known = set(re.findall(r'new DeviceProfile\("([^"]+)"\)', bt))
    jack = registry[registry.index("JackModelNames"):registry.index("};", registry.index("JackModelNames"))]
    known |= set(re.findall(r'"([^"]+)"', jack))
    assert known == set(MODEL_ROUTING), known ^ set(MODEL_ROUTING)


def test_run_bat_routes_each_model(_):
    level_cmd, rs_cmd = bat_powershell("LEVEL_MATCH"), bat_powershell("MODEL_IS_RS")
    for name, (level, rs) in MODEL_ROUTING.items():
        env = {"DEVICE_NAME": name}
        assert run_ps(level_cmd, env=env) == ("YES" if level else "NO"), name
        assert run_ps(rs_cmd, env=env) == ("YES" if rs else "NO"), name


def test_run_bat_bluetooth_cleanup_only_for_real_macs(_):
    line = next(l for l in bat_text().splitlines() if "Remove-PnpDevice" in l)
    assert "Where-Object { $_.InstanceId -match $mac } | Remove-PnpDevice" in line, "must only unpair the tested MAC"
    mac_expr = re.search(r'(\$mac = \(.*?\));', line).group(1)
    for value, expected in [("AA:BB:CC:DD:EE:FF", "12"), ("JACK", "2"), ("USB", "1"), ("", "0")]:
        assert run_ps(f"{mac_expr}; $mac.Length", env={"DEVICE_MAC": value}) == expected, value


# ── db_chart.py: what LevelTest feeds it ─────────────────────────────────

def write_wav(path, channels, width, fn, n=22050):
    with wave.open(str(path), "wb") as w:
        w.setnchannels(channels)
        w.setsampwidth(width)
        w.setframerate(44100)
        frames = bytearray()
        for i in range(n):
            for c in range(channels):
                v = fn(i, c)
                if width == 1:
                    frames += struct.pack("<B", int((v + 1) * 127.5))
                elif width == 2:
                    frames += struct.pack("<h", int(v * 32767))
                elif width == 3:
                    frames += int(v * 8388607).to_bytes(3, "little", signed=True)
                else:
                    frames += struct.pack("<i", int(v * 2147483647))
        w.writeframes(bytes(frames))


def strict_json(text):
    def reject(c):
        raise ValueError(f"{c} is not valid JSON for LevelTest (System.Text.Json)")
    return json.loads(text, parse_constant=reject)


def test_db_chart_handles_any_stereo_recording(tmp):
    sine = lambda i, c: 0.5 * math.sin(2 * math.pi * 440 * i / 44100)
    cases = {
        "silence": (2, 2, lambda i, c: 0.0, 22050),
        "pcm8": (2, 1, sine, 22050),
        "pcm24": (2, 3, sine, 22050),
        "pcm32": (2, 4, sine, 22050),
        "tiny": (2, 2, sine, 10),
        "empty": (2, 2, sine, 0),
        "one_dead_channel": (2, 2, lambda i, c: sine(i, c) if c == 0 else 0.0, 22050),
    }
    for name, (ch, width, fn, n) in cases.items():
        wav, js = tmp / f"{name}.wav", tmp / f"{name}.json"
        write_wav(wav, ch, width, fn, n)
        run = subprocess.run([sys.executable, "-I", str(SCRIPTS / "db_chart.py"), "--input", str(wav),
                              "--json-out", str(js)], capture_output=True, text=True)
        assert run.returncode == 0, (name, run.stderr)
        data = strict_json(js.read_text())
        channels = {m["channel"] for m in data["measurements"]}
        assert {"Left", "Right"} <= channels, (name, channels)


def test_db_chart_rejects_bad_input(tmp):
    write_wav(tmp / "mono.wav", 1, 2, lambda i, c: 0.1)
    (tmp / "garbage.wav").write_text("not a wav")
    for name in ("mono", "garbage", "missing"):
        run = subprocess.run([sys.executable, "-I", str(SCRIPTS / "db_chart.py"), "--input",
                              str(tmp / f"{name}.wav"), "--json-out", str(tmp / f"{name}.json")],
                             capture_output=True, text=True)
        assert run.returncode != 0 and not (tmp / f"{name}.json").exists(), name


# ── runner ───────────────────────────────────────────────────────────────

def main():
    strict = os.environ.get("REQUIRE_ALL") == "1"
    tests = [v for k, v in sorted(globals().items()) if k.startswith("test_")]
    failed, skipped = [], []
    with tempfile.TemporaryDirectory() as td:
        for t in tests:
            tmp = Path(tempfile.mkdtemp(dir=td))
            try:
                t(tmp)
                print(f"PASS {t.__name__}")
            except Skip as why:
                skipped.append(t.__name__)
                print(f"SKIP {t.__name__}: {why}")
            except Exception as exc:
                failed.append(t.__name__)
                print(f"FAIL {t.__name__}: {type(exc).__name__}: {exc}")
    print(f"\n{len(tests) - len(failed) - len(skipped)} passed, {len(failed)} failed, {len(skipped)} skipped.")
    if failed or (strict and skipped):
        sys.exit(1)


if __name__ == "__main__":
    main()
