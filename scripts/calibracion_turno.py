#!/usr/bin/env python3
"""Station release at the start of each shift (customer "Tooling Calibration").

  CHECK 1  background noise < 40 dB SPL on L and R (nothing on the E.A.R.S.)
  CHECK 2  Golden Unit, 1 kHz tone on L: 79-83 dB SPL
  CHECK 3  Golden Unit, 1 kHz tone on R: 79-83 dB SPL
  CHECK 4  |L - R| <= 2 dB

PASS releases the station until the next shift starts. Every attempt, PASS or
FAIL, is appended to registro_calibracion.csv. The limits are the customer's,
so they are constants here, not station settings.

dB SPL = dBFS + spl_offset_db - RAW(1 kHz) of that channel. Until spl_offset_db
is measured with REW (README, "How dB SPL is computed"), the estimate from the
miniDSP manual is used and every record says so.

  calibracion_turno.py --estado    exit 0 if this shift is released, else 1
  calibracion_turno.py --info      station settings as JSON (for LevelTest)
  calibracion_turno.py --configurar [--si-falta]
                                   ask for station name, E.A.R.S. serial and Golden Unit ID
                                   (build-all.bat runs it with --si-falta)
  calibracion_turno.py --ruido R.wav --golden-l L.wav --golden-r R.wav --empleado N
                                   analyze one attempt: exit 0 PASS, 1 FAIL
Exit 2: configuration or record problem; nothing was released.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import os
import re
import sys
import wave
from datetime import datetime, timedelta
from pathlib import Path

from db_chart import calc_rms, db_from_amplitude, pcm_to_floats, split_channels

NOISE_MAX_SPL = 40.0
GOLDEN_MIN_SPL = 79.0
GOLDEN_MAX_SPL = 83.0
BALANCE_MAX_DB = 2.0
TONE_HZ = 1000.0
SAMPLE_RATE = 48000          # miniDSP: calibration files are valid at 48 kHz only
EARS_GAIN_DB = 18            # gain the calibration files were made at
CLIP_PEAK_DBFS = -0.1
TRIM_S = 1.0                 # dropped from each end: device start-up and Bluetooth latency

# One shift, 06:00-15:30. A release lasts until the next shift start, so overtime
# after 15:30 stays released and the next morning needs a new calibration.
DEFAULT_TURNOS = {"1": "06:00"}
# miniDSP manual, REW screenshot: 83.9 dB SPL at -38.5 dBFS. An estimate, not this unit.
ESTIMATED_SPL_OFFSET_DB = 122.4
STATUS_FILE = Path("calibracion.txt")
RECORD_FILE = Path("registro_calibracion.csv")
EARS_DIR = Path(__file__).resolve().parent / "ears"
CONFIG_DIRS = [Path(__file__).resolve().parent]   # then the working folder, as converter.py

RECORD_FIELDS = [
    "Fecha", "Hora", "Turno", "Estación", "ID del miniDSP EARS", "ID de la Golden Unit",
    "Ruido L (dB SPL)", "Ruido R (dB SPL)", "SPL Golden L (dB SPL)", "SPL Golden R (dB SPL)",
    "Diferencia L-R (dB)", "Resultado general", "Número de empleado", "Comentarios",
    "Intento", "Detalle",
]


class ConfigError(Exception):
    pass


def load_config() -> dict:
    """The "calibracion" section of config.json, validated. Raises ConfigError."""
    data = {}
    for base in (*CONFIG_DIRS, Path.cwd()):
        p = base / "config.json"
        if p.exists():
            try:
                data = json.loads(p.read_text(encoding="utf-8"))
            except Exception as e:
                raise ConfigError(f"{p} no es JSON valido: {e}")
            break
    cfg = dict(data.get("calibracion") or {})

    missing = [k for k in ("estacion", "ears_serial", "golden_unit_id")
               if not str(cfg.get(k) or "").strip()]
    cfg["spl_offset_estimated"] = cfg.get("spl_offset_db") is None
    if cfg["spl_offset_estimated"]:
        cfg["spl_offset_db"] = ESTIMATED_SPL_OFFSET_DB
    elif not isinstance(cfg["spl_offset_db"], (int, float)):
        missing.append("spl_offset_db (numero)")
    vol = cfg.setdefault("golden_volume_pct", None)   # None: LevelTest leaves the volume alone
    if vol is not None and (not isinstance(vol, int) or not 1 <= vol <= 100):
        missing.append("golden_volume_pct (1-100)")
    if missing:
        raise ConfigError("Falta en scripts/config.json, seccion \"calibracion\": " + ", ".join(missing))

    turnos = cfg.get("turnos") or DEFAULT_TURNOS
    for name, hhmm in turnos.items():
        if not re.fullmatch(r"([01]\d|2[0-3]):[0-5]\d", str(hhmm)):
            raise ConfigError(f"Turno {name}: hora de inicio invalida \"{hhmm}\" (use HH:MM)")
    cfg["turnos"] = turnos
    cfg["raw"] = {ch: load_raw(cfg["ears_serial"], ch) for ch in ("L", "R")}
    return cfg


def load_raw(serial: str, channel: str) -> list[tuple[float, float]]:
    """(freq, dB) points of the miniDSP RAW calibration file for this unit and channel."""
    digits = re.sub(r"\D", "", serial)
    path = EARS_DIR / digits / f"{channel}_RAW_{digits}.txt"
    if not path.exists():
        raise ConfigError(f"No esta el archivo de calibracion {path.name} del E.A.R.S. {serial} "
                          f"(descarguelo de miniDSP por numero de serie y copielo a scripts/ears/{digits}/)")
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    header = re.search(r"EARS Serial\s*([\d-]+)", lines[0] if lines else "")
    if not header or re.sub(r"\D", "", header.group(1)) != digits:
        raise ConfigError(f"{path.name} no corresponde al E.A.R.S. {serial}")
    points = []
    for line in lines:
        parts = line.split()
        if len(parts) >= 2 and not line.lstrip().startswith(("*", '"')):
            try:
                points.append((float(parts[0]), float(parts[1])))
            except ValueError:
                continue
    if len(points) < 2:
        raise ConfigError(f"{path.name} no tiene datos de calibracion")
    return sorted(points)


def raw_at(points: list[tuple[float, float]], freq: float) -> float:
    """Calibration value at freq, interpolated on a log-frequency axis."""
    if freq <= points[0][0]:
        return points[0][1]
    for (f1, d1), (f2, d2) in zip(points, points[1:]):
        if f1 <= freq <= f2:
            t = (math.log10(freq) - math.log10(f1)) / (math.log10(f2) - math.log10(f1))
            return d1 + t * (d2 - d1)
    return points[-1][1]


def current_shift(turnos: dict, now: datetime) -> tuple[str, datetime]:
    """(shift name, start) of the shift running at `now`. A night shift crosses midnight."""
    starts = []
    for name, hhmm in turnos.items():
        h, m = (int(x) for x in hhmm.split(":"))
        for days_back in (0, 1):
            start = (now - timedelta(days=days_back)).replace(hour=h, minute=m, second=0, microsecond=0)
            if start <= now:
                starts.append((start, name))
    start, name = max(starts)
    return name, start


def validate_employee(text: str) -> str | None:
    """Error message for an unusable employee number, None if it can go on the record."""
    text = text.strip()
    if not text:
        return "Escriba su numero de empleado."
    # TODO(human): add the format rule for Reconext employee numbers here.
    return None


def configure(only_if_missing: bool, ask=input) -> int:
    """Write estacion / ears_serial / golden_unit_id into config.json next to this script."""
    path = CONFIG_DIRS[0] / "config.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"endpoint": ""}
    except Exception as e:
        print(f"{path} no es JSON valido ({e}); corrijalo a mano.")
        return 2
    cal = data.setdefault("calibracion", {})
    if only_if_missing and all(str(cal.get(k) or "").strip() for k in ("estacion", "ears_serial", "golden_unit_id")):
        print(f"Calibracion configurada: estacion {cal['estacion']}, E.A.R.S. {cal['ears_serial']}, "
              f"Golden Unit {cal['golden_unit_id']}.")
        return 0

    units = sorted(d.name for d in EARS_DIR.iterdir() if d.is_dir()) if EARS_DIR.exists() else []
    defaults = {
        "estacion": cal.get("estacion") or os.environ.get("COMPUTERNAME", ""),
        "ears_serial": cal.get("ears_serial") or (f"{units[0][:3]}-{units[0][3:]}" if len(units) == 1 else ""),
        "golden_unit_id": cal.get("golden_unit_id") or "",
    }
    prompts = {
        "estacion": "Nombre de la estacion",
        "ears_serial": "Serie del E.A.R.S. (etiqueta del equipo)",
        "golden_unit_id": "ID de la Golden Unit (HDB 630)",
    }
    print("Configuracion de la calibracion de turno (Enter conserva el valor entre corchetes).")
    for key, label in prompts.items():
        while True:
            try:
                value = ask(f"{label} [{defaults[key]}]: ").strip() or defaults[key]
            except EOFError:
                print("\nSin respuesta: la configuracion no se guardo.")
                return 2
            if not value:
                print("  Este dato es obligatorio.")
                continue
            if key == "ears_serial":
                try:
                    load_raw(value, "L"), load_raw(value, "R")
                except ConfigError as e:
                    print(f"  {e}")
                    continue
            cal[key] = value
            break
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"Guardado en {path}.")
    return 0


def is_released(cfg: dict, now: datetime) -> tuple[bool, str]:
    try:
        status = json.loads(STATUS_FILE.read_text(encoding="utf-8"))
    except FileNotFoundError:
        return False, "sin calibracion registrada"
    except Exception as e:
        return False, f"calibracion.txt ilegible ({e})"
    name, start = current_shift(cfg["turnos"], now)
    if status.get("resultado") != "PASS":
        return False, "la ultima calibracion no paso"
    if status.get("turno_inicio") != start.isoformat(timespec="minutes"):
        return False, f"la liberacion es de otro turno (turno actual {name} desde {start:%Y-%m-%d %H:%M})"
    for key in ("estacion", "ears_serial", "golden_unit_id"):
        if status.get(key) != cfg[key]:
            return False, f"{key} cambio desde la liberacion"
    return True, f"turno {name} liberado el {status.get('date')} {status.get('time')}"


class BadRecording(Exception):
    pass


def read_channels(path: Path) -> tuple[list[float], list[float]]:
    """L and R samples with TRIM_S cut from each end. Raises BadRecording."""
    try:
        with wave.open(str(path), "rb") as wf:
            rate, channels, width = wf.getframerate(), wf.getnchannels(), wf.getsampwidth()
            raw = wf.readframes(wf.getnframes())
    except (OSError, wave.Error, EOFError) as e:
        raise BadRecording(f"{path.name}: no se pudo leer ({e})")
    if rate != SAMPLE_RATE:
        raise BadRecording(f"{path.name}: grabado a {rate} Hz, se requiere {SAMPLE_RATE} Hz")
    if channels != 2:
        raise BadRecording(f"{path.name}: {channels} canal(es), se requieren 2 (L y R)")
    left, right = split_channels(pcm_to_floats(raw, width), channels)
    trim = int(TRIM_S * rate)
    if len(left) - 2 * trim < rate:
        raise BadRecording(f"{path.name}: grabacion demasiado corta")
    return left[trim:-trim], right[trim:-trim]


def level(samples: list[float]) -> tuple[float, float]:
    """(RMS dBFS, peak dBFS)."""
    return db_from_amplitude(calc_rms(samples)), db_from_amplitude(max((abs(s) for s in samples), default=0.0))


def analyze(cfg: dict, noise_wav: Path, golden_l_wav: Path, golden_r_wav: Path) -> dict:
    """Readings and the four checks. Bench problems become FAIL with the reason in "problemas"."""
    corr = {ch: cfg["spl_offset_db"] - raw_at(cfg["raw"][ch], TONE_HZ) for ch in ("L", "R")}

    def spl(dbfs: float, ch: str) -> float:
        return round(dbfs + corr[ch], 1)

    problems = []
    noise = {"L": None, "R": None}
    golden = {"L": None, "R": None}
    noise_dbfs = {}
    try:
        nl, nr = read_channels(noise_wav)
        for ch, samples in (("L", nl), ("R", nr)):
            dbfs, peak = level(samples)
            noise_dbfs[ch] = (round(dbfs, 2), round(peak, 2))
            noise[ch] = spl(dbfs, ch)
    except BadRecording as e:
        problems.append(str(e))
    for ch, path in (("L", golden_l_wav), ("R", golden_r_wav)):
        try:
            left, right = read_channels(path)
            dbfs, peak = level(left if ch == "L" else right)
            if peak >= CLIP_PEAK_DBFS:
                problems.append(f"Golden {ch}: saturacion ({peak:.1f} dBFS); revise volumen y ganancia del E.A.R.S.")
            golden[ch] = spl(dbfs, ch)
        except BadRecording as e:
            problems.append(str(e))

    diff = None if None in golden.values() else round(abs(golden["L"] - golden["R"]), 1)
    checks = [
        ("CHECK 1 Ruido de fondo", f"L {noise['L']} / R {noise['R']} dB SPL", f"< {NOISE_MAX_SPL:g}",
         None not in noise.values() and max(noise.values()) < NOISE_MAX_SPL),
        ("CHECK 2 Golden L 1 kHz", f"{golden['L']} dB SPL", f"{GOLDEN_MIN_SPL:g}-{GOLDEN_MAX_SPL:g}",
         golden["L"] is not None and GOLDEN_MIN_SPL <= golden["L"] <= GOLDEN_MAX_SPL),
        ("CHECK 3 Golden R 1 kHz", f"{golden['R']} dB SPL", f"{GOLDEN_MIN_SPL:g}-{GOLDEN_MAX_SPL:g}",
         golden["R"] is not None and GOLDEN_MIN_SPL <= golden["R"] <= GOLDEN_MAX_SPL),
        ("CHECK 4 Diferencia L-R", f"{diff} dB", f"<= {BALANCE_MAX_DB:g}",
         diff is not None and diff <= BALANCE_MAX_DB),
    ]
    return {"noise": noise, "noise_dbfs": noise_dbfs, "golden": golden, "diff": diff,
            "checks": checks, "problems": problems}


def input_problems(input_name: str | None, os_rate: int | None) -> list[str]:
    """E.A.R.S. settings the calibration files depend on, from what LevelTest saw."""
    problems = []
    gain = re.search(r"Gain:\s*(\d+)\s*dB", input_name or "", re.IGNORECASE)
    if gain and int(gain.group(1)) != EARS_GAIN_DB:
        problems.append(f"E.A.R.S. con ganancia {gain.group(1)} dB; los archivos de calibracion son para {EARS_GAIN_DB} dB")
    if os_rate and os_rate != SAMPLE_RATE:
        problems.append(f"Windows tiene el E.A.R.S. a {os_rate} Hz; configurelo a {SAMPLE_RATE} Hz")
    return problems


def append_record(row: dict) -> None:
    new = not RECORD_FILE.exists() or RECORD_FILE.stat().st_size == 0
    with RECORD_FILE.open("a", newline="", encoding="utf-8-sig") as f:
        writer = csv.DictWriter(f, fieldnames=RECORD_FIELDS)
        if new:
            writer.writeheader()
        writer.writerow(row)


def write_status(payload: dict) -> None:
    tmp = STATUS_FILE.with_suffix(".tmp")
    tmp.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    os.replace(tmp, STATUS_FILE)


def fmt(value) -> str:
    return "" if value is None else f"{value:.1f}"


def run_attempt(cfg: dict, args, now: datetime) -> int:
    result = analyze(cfg, Path(args.ruido), Path(args.golden_l), Path(args.golden_r))
    result["problems"] = input_problems(args.entrada, args.frecuencia_os) + result["problems"]
    passed = not result["problems"] and all(ok for *_, ok in result["checks"])
    shift, start = current_shift(cfg["turnos"], now)
    verdict = "PASS" if passed else "FAIL"

    notes = ["SPL estimado (spl_offset_db sin medir)"] if cfg["spl_offset_estimated"] else []
    detail = "; ".join(notes + result["problems"] + [f"{name} fuera de limite"
                                                     for name, _, _, ok in result["checks"] if not ok])
    try:
        append_record({
            "Fecha": now.strftime("%Y-%m-%d"), "Hora": now.strftime("%H:%M:%S"), "Turno": shift,
            "Estación": cfg["estacion"], "ID del miniDSP EARS": cfg["ears_serial"],
            "ID de la Golden Unit": cfg["golden_unit_id"],
            "Ruido L (dB SPL)": fmt(result["noise"]["L"]), "Ruido R (dB SPL)": fmt(result["noise"]["R"]),
            "SPL Golden L (dB SPL)": fmt(result["golden"]["L"]), "SPL Golden R (dB SPL)": fmt(result["golden"]["R"]),
            "Diferencia L-R (dB)": fmt(result["diff"]), "Resultado general": verdict,
            "Número de empleado": args.empleado.strip(), "Comentarios": args.comentarios.strip(),
            "Intento": args.intento, "Detalle": detail,
        })
    except OSError as e:
        print(f"No se pudo escribir {RECORD_FILE} ({e}). Cierrelo si esta abierto en Excel y repita.")
        STATUS_FILE.unlink(missing_ok=True)
        return 2

    if passed:
        write_status({
            "resultado": "PASS", "date": now.strftime("%Y-%m-%d"), "time": now.strftime("%H:%M:%S"),
            "turno": shift, "turno_inicio": start.isoformat(timespec="minutes"),
            "estacion": cfg["estacion"], "ears_serial": cfg["ears_serial"],
            "golden_unit_id": cfg["golden_unit_id"],
            "ruido_l_spl": result["noise"]["L"], "ruido_r_spl": result["noise"]["R"],
            "golden_l_spl": result["golden"]["L"], "golden_r_spl": result["golden"]["R"],
            "diferencia_db": result["diff"],
            # db_chart.py uses the noise floor as its "ambient only" baseline.
            "left_dbfs": result["noise_dbfs"]["L"][0], "left_peak": result["noise_dbfs"]["L"][1],
            "right_dbfs": result["noise_dbfs"]["R"][0], "right_peak": result["noise_dbfs"]["R"][1],
        })
    else:
        STATUS_FILE.unlink(missing_ok=True)

    for name, value, limit, ok in result["checks"]:
        print(f"{'OK  ' if ok else 'FALLA'} {name}: {value} (limite {limit})")
    for p in result["problems"]:
        print(f"FALLA {p}")
    if cfg["spl_offset_estimated"]:
        print("Nota: dB SPL estimado; spl_offset_db no se ha medido con REW.")
    print(f"RESULTADO: {verdict} - turno {shift}, intento {args.intento}")
    return 0 if passed else 1


def main(argv: list[str] | None = None, now: datetime | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--estado", action="store_true")
    p.add_argument("--info", action="store_true")
    p.add_argument("--configurar", action="store_true")
    p.add_argument("--si-falta", action="store_true", help="with --configurar: only ask if something is missing")
    p.add_argument("--ruido")
    p.add_argument("--golden-l")
    p.add_argument("--golden-r")
    p.add_argument("--empleado", default="")
    p.add_argument("--comentarios", default="")
    p.add_argument("--intento", type=int, default=1)
    p.add_argument("--entrada", help="input device name as LevelTest saw it")
    p.add_argument("--frecuencia-os", type=int, help="sample rate Windows has for the E.A.R.S.")
    args = p.parse_args(argv)
    now = now or datetime.now()
    if args.configurar:
        return configure(args.si_falta)

    try:
        cfg = load_config()
    except ConfigError as e:
        print(f"Calibracion no configurada: {e}")
        return 2

    if args.estado:
        ok, why = is_released(cfg, now)
        print(("Estacion liberada: " if ok else "Calibracion de turno requerida: ") + why)
        return 0 if ok else 1

    if args.info:
        shift, start = current_shift(cfg["turnos"], now)
        print(json.dumps({k: cfg[k] for k in ("estacion", "ears_serial", "golden_unit_id", "golden_volume_pct")}
                         | {"turno": shift, "turno_inicio": start.isoformat(timespec="minutes")},
                         ensure_ascii=False))
        return 0

    if not (args.ruido and args.golden_l and args.golden_r):
        p.error("use --estado, --info, or --ruido/--golden-l/--golden-r")
    error = validate_employee(args.empleado)
    if error:
        print(error)
        return 2
    return run_attempt(cfg, args, now)


if __name__ == "__main__":
    sys.exit(main())
