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
  calibracion_turno.py --configurar
                                   optional: set station name, E.A.R.S. serial and Golden Unit ID
                                   (otherwise: PC name, the only unit in ears/, "sin registrar")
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
import socket
import subprocess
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
TONE_MIN_SNR_DB = 20.0       # 1 kHz must stand this far above the same band in CHECK 1
SILENT_INPUT_DBFS = -90.0    # CHECK 1 this low and no tone either: the E.A.R.S. is not recording
DEFAULT_GOLDEN_VOLUME_PCT = 50   # Windows volume, applied and unmuted on both channels every attempt
DEFAULT_GOLDEN_TONE_DBFS = -6.0  # tone peak level; the dB knob that sets where the Golden lands
GOLDEN_TONE_RANGE = (-60.0, -1.0)
GOLDEN_TARGET_SPL = (GOLDEN_MIN_SPL + GOLDEN_MAX_SPL) / 2
# Octave bands for the CHECK 1 breakdown, with IEC A-weighting at each centre.
OCTAVES = [(31.5, -39.4), (63, -26.2), (125, -16.1), (250, -8.6), (500, -3.2),
           (1000, 0.0), (2000, 1.2), (4000, 1.0), (8000, -1.1)]
TRIM_S = 1.0                 # dropped from each end: device start-up and Bluetooth latency

# One shift, 06:00-15:30. A release lasts until the next shift start, so overtime
# after 15:30 stays released and the next morning needs a new calibration.
DEFAULT_TURNOS = {"1": "06:00"}
# miniDSP manual, REW screenshot: 83.9 dB SPL at -38.5 dBFS. An estimate, not this unit.
ESTIMATED_SPL_OFFSET_DB = 122.4
DEFAULT_GOLDEN_UNIT_ID = "sin registrar"   # until golden_unit_id is set in config.json
# Units move between PCs. Each attempt asks Windows which E.A.R.S. is plugged in and applies
# that unit's own files. If Windows does not say, the station applies a common curve: the
# midpoint of every unit in ears/, which keeps the worst unit as close as possible.
# ears_serial in config.json overrides both.
EARS_AVERAGE = "promedio"
# Read-only: the E.A.R.S. audio device and its parent USB device, whose ID carries the
# USB serial number when the device reports one. miniDSP's USB vendor ID is 2752.
DETECT_PS = (
    "$d = Get-PnpDevice -PresentOnly | Where-Object { $_.FriendlyName -like '*E.A.R.S*' -or $_.FriendlyName -like '*EARS*' -or "
    "$_.InstanceId -like 'USB\\VID_2752*' }; "
    "foreach ($x in $d) { $x.InstanceId; "
    "(Get-PnpDeviceProperty -InstanceId $x.InstanceId -KeyName DEVPKEY_Device_Parent "
    "-ErrorAction SilentlyContinue).Data }"
)
STATUS_FILE = Path("calibracion.txt")
RECORD_FILE = Path("registro_calibracion.csv")
EARS_DIR = Path(__file__).resolve().parent / "ears"
CONFIG_DIRS = [Path(__file__).resolve().parent]   # then the working folder, as converter.py

RECORD_FIELDS = [
    "Fecha", "Hora", "Turno", "Estación", "ID del miniDSP EARS", "ID de la Golden Unit",
    "Ruido L (dBA)", "Ruido R (dBA)", "SPL Golden L (dB SPL)", "SPL Golden R (dB SPL)",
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

    cfg |= default_identity(cfg)
    missing = []
    cfg["spl_offset_estimated"] = cfg.get("spl_offset_db") is None
    if cfg["spl_offset_estimated"]:
        cfg["spl_offset_db"] = ESTIMATED_SPL_OFFSET_DB
    elif not isinstance(cfg["spl_offset_db"], (int, float)):
        missing.append("spl_offset_db (numero)")
    if cfg.get("golden_volume_pct") is None:
        cfg["golden_volume_pct"] = DEFAULT_GOLDEN_VOLUME_PCT
    vol = cfg["golden_volume_pct"]
    if not isinstance(vol, int) or not 1 <= vol <= 100:
        missing.append("golden_volume_pct (1-100)")
    if cfg.get("golden_tono_dbfs") is None:
        cfg["golden_tono_dbfs"] = DEFAULT_GOLDEN_TONE_DBFS
    tone_db = cfg["golden_tono_dbfs"]
    low, high = GOLDEN_TONE_RANGE
    if isinstance(tone_db, bool) or not isinstance(tone_db, (int, float)) or not low <= tone_db <= high:
        missing.append(f"golden_tono_dbfs ({low:g} a {high:g})")
    if missing:
        raise ConfigError("Falta en scripts/config.json, seccion \"calibracion\": " + ", ".join(missing))

    turnos = cfg.get("turnos") or DEFAULT_TURNOS
    for name, hhmm in turnos.items():
        if not re.fullmatch(r"([01]\d|2[0-3]):[0-5]\d", str(hhmm)):
            raise ConfigError(f"Turno {name}: hora de inicio invalida \"{hhmm}\" (use HH:MM)")
    cfg["turnos"] = turnos
    cfg["ears_detected"] = False
    if cfg["ears_serial"] == EARS_AVERAGE:
        detected = detect_ears_serial()
        if detected:
            cfg["ears_serial"], cfg["ears_detected"] = detected, True
    if cfg["ears_serial"] == EARS_AVERAGE:
        cfg["raw"] = {ch: average_raw(ch) for ch in ("L", "R")}
        cfg["ears_uncertainty"] = average_uncertainty(cfg["raw"])
    else:
        cfg["raw"] = {ch: load_raw(cfg["ears_serial"], ch) for ch in ("L", "R")}
    return cfg


def default_identity(cal: dict) -> dict:
    """estacion / ears_serial / golden_unit_id, taking what config.json lacks from the station itself.

    Nobody has to type them: the PC name, the average of every E.A.R.S. in
    scripts/ears/, and a Golden Unit ID that says it was not registered.
    """
    ident = {k: str(cal.get(k) or "").strip() for k in ("estacion", "ears_serial", "golden_unit_id")}
    if not ident["estacion"]:
        ident["estacion"] = os.environ.get("COMPUTERNAME") or socket.gethostname()
    if not ident["ears_serial"]:
        ident["ears_serial"] = EARS_AVERAGE
    if not ident["golden_unit_id"]:
        ident["golden_unit_id"] = DEFAULT_GOLDEN_UNIT_ID
    return ident


def ears_units() -> list[str]:
    """Serials (860-xxxx) of every unit with a folder in scripts/ears/."""
    folders = sorted(d.name for d in EARS_DIR.iterdir() if d.is_dir()) if EARS_DIR.exists() else []
    return [f"{d[:3]}-{d[3:]}" for d in folders]


def average_raw(channel: str) -> list[tuple[float, float]]:
    """Common RAW curve: at each frequency, the midpoint between the lowest and highest unit.

    A plain mean lets one unusual unit sit far from it (860-5195 L is -2.2 dB at 1 kHz);
    the midpoint makes the worst unit as close as any curve can.
    """
    curves = [load_raw(serial, channel) for serial in ears_units()]
    if not curves:
        raise ConfigError("No hay archivos de calibracion en scripts/ears/ (descarguelos de miniDSP por numero de serie)")
    out = []
    for f, _ in curves[0]:
        values = [raw_at(c, f) for c in curves]
        out.append((f, (min(values) + max(values)) / 2))
    return out


def average_uncertainty(common: dict) -> tuple[float, float]:
    """(level, L-R) worst-case error at 1 kHz of the common curve against each unit's own files."""
    level = balance = 0.0
    centre = {ch: raw_at(common[ch], TONE_HZ) for ch in ("L", "R")}
    for serial in ears_units():
        own = {ch: raw_at(load_raw(serial, ch), TONE_HZ) for ch in ("L", "R")}
        level = max(level, *(abs(own[ch] - centre[ch]) for ch in ("L", "R")))
        balance = max(balance, abs((own["L"] - own["R"]) - (centre["L"] - centre["R"])))
    return round(level, 1), round(balance, 1)


def windows_device_ids() -> list[str]:
    """PnP instance IDs of the E.A.R.S. and its USB parent; empty off Windows or on any error."""
    if os.name != "nt":
        return []
    try:
        out = subprocess.run(["powershell", "-NoProfile", "-NonInteractive", "-Command", DETECT_PS],
                             capture_output=True, text=True, timeout=30)
    except (OSError, subprocess.SubprocessError):
        return []
    return [line.strip() for line in out.stdout.splitlines() if line.strip()]


def detect_ears_serial(ids: list[str] | None = None) -> str | None:
    """The connected unit, if Windows reports exactly one serial we have files for."""
    ids = windows_device_ids() if ids is None else ids
    found = set()
    for serial in ears_units():
        digits = serial.replace("-", "")
        pattern = re.compile(rf"(?<![0-9A-Za-z]){digits[:3]}-?{digits[3:]}(?![0-9A-Za-z])")
        if any(pattern.search(text) for text in ids):
            found.add(serial)
    return found.pop() if len(found) == 1 else None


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


def configure(ask=input) -> int:
    """Optional: write estacion / ears_serial / golden_unit_id into config.json next to this script."""
    path = CONFIG_DIRS[0] / "config.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"endpoint": ""}
    except Exception as e:
        print(f"{path} no es JSON valido ({e}); corrijalo a mano.")
        return 2
    cal = data.setdefault("calibracion", {})
    defaults = default_identity(cal)
    prompts = {
        "estacion": "Nombre de la estacion",
        "ears_serial": f"Serie del E.A.R.S. (etiqueta del equipo, o {EARS_AVERAGE})",
        "golden_unit_id": "ID de la Golden Unit (HDB 630 o HD 660S2)",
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
            if key == "ears_serial" and value != EARS_AVERAGE:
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


def _polymul(a: list[float], b: list[float]) -> list[float]:
    out = [0.0] * (len(a) + len(b) - 1)
    for i, x in enumerate(a):
        for j, y in enumerate(b):
            out[i + j] += x * y
    return out


def a_weighting(rate: int) -> tuple[list[float], list[float]]:
    """IEC 61672 A-weighting as a digital filter (bilinear transform), 0 dB at 1 kHz."""
    poles = [20.598997, 20.598997, 107.65265, 737.86223, 12194.217, 12194.217]
    k = 2 * rate
    # Analog H(s) = s^4 / prod(s + w); each (s + w) -> (k(1 - z^-1) + w(1 + z^-1)) / (1 + z^-1).
    b = [1.0]
    for _ in range(4):
        b = _polymul(b, [k, -k])
    b = _polymul(b, [1.0, 2.0, 1.0])            # (1 + z^-1)^2 left over from the degree difference
    a = [1.0]
    for f in poles:
        w = 2 * math.pi * f
        a = _polymul(a, [k + w, w - k])
    z = complex(math.cos(2 * math.pi * TONE_HZ / rate), -math.sin(2 * math.pi * TONE_HZ / rate))
    num = sum(c * z ** i for i, c in enumerate(b))
    den = sum(c * z ** i for i, c in enumerate(a))
    gain = abs(num / den)
    a0 = a[0]
    return [c / a0 / gain for c in b], [c / a0 for c in a]


def lfilter(b: list[float], a: list[float], samples: list[float]) -> list[float]:
    """IIR filter, direct form II transposed; a[0] must be 1."""
    state = [0.0] * (len(a) - 1)
    order = len(state)
    out = []
    for x in samples:
        y = b[0] * x + state[0]
        for i in range(order - 1):
            state[i] = b[i + 1] * x - a[i + 1] * y + state[i + 1]
        state[order - 1] = b[order] * x - a[order] * y
        out.append(y)
    return out


def _rms_dbfs(samples: list[float], skip: int) -> float:
    tail = samples[skip:]
    return db_from_amplitude(math.sqrt(sum(y * y for y in tail) / len(tail)) if tail else 0.0)


def a_weighted_dbfs(samples: list[float], rate: int) -> float:
    """A-weighted RMS level. Drops rumble and DC that dominate an unweighted reading."""
    return _rms_dbfs(lfilter(*a_weighting(rate), samples), int(0.2 * rate))


def octave_dbfs(samples: list[float], rate: int, seconds: float = 2.0) -> list[tuple[float, float]]:
    """A-weighted level per octave band of a short excerpt: where the noise comes from.

    A-weighting goes first, so a loud hum cannot leak into the next band and look
    louder there than it is. Each band is two cascaded RBJ band-pass biquads.
    """
    settle = int(0.2 * rate)
    weighted = lfilter(*a_weighting(rate), samples[:settle + int(seconds * rate)])
    bands = []
    for fc, _ in OCTAVES:
        w0 = 2 * math.pi * fc / rate
        alpha = math.sin(w0) / (2 * math.sqrt(2))          # Q = sqrt(2): one octave wide
        a0 = 1 + alpha
        b = [alpha / a0, 0.0, -alpha / a0]
        a = [1.0, -2 * math.cos(w0) / a0, (1 - alpha) / a0]
        bands.append((fc, _rms_dbfs(lfilter(b, a, lfilter(b, a, weighted)), 2 * settle)))
    return bands


def noise_source(fc: float) -> str:
    if fc <= 125:
        return ("baja frecuencia: zumbido electrico de 60 Hz (cable USB, tierra, fuente cerca del E.A.R.S.), "
                "aire acondicionado o vibracion de la mesa")
    if fc <= 4000:
        return "banda de voz y maquinas: el ruido del area llega al E.A.R.S."
    return "agudos: siseo electrico o aire comprimido"


def tone_dbfs(samples: list[float], rate: int, freq: float = TONE_HZ) -> float:
    """RMS level of the freq component only, averaged over 0.1 s Hann blocks.

    Broadband RMS counts room rumble as if it were the tone. Short blocks keep a
    Bluetooth clock that runs slightly off 48 kHz inside the measured band.
    """
    n = rate // 10
    window = [0.5 - 0.5 * math.cos(2 * math.pi * i / n) for i in range(n)]
    cos_w = [window[i] * math.cos(2 * math.pi * freq * i / rate) for i in range(n)]
    sin_w = [window[i] * math.sin(2 * math.pi * freq * i / rate) for i in range(n)]
    coherent = sum(window)
    powers = []
    for start in range(0, len(samples) - n + 1, n):
        block = samples[start:start + n]
        re = sum(x * c for x, c in zip(block, cos_w))
        im = sum(x * s for x, s in zip(block, sin_w))
        peak = 2 * math.hypot(re, im) / coherent
        powers.append(peak * peak / 2)
    return db_from_amplitude(math.sqrt(sum(powers) / len(powers)) if powers else 0.0)


def same_signal(left: list[float], right: list[float]) -> bool:
    """L and R sample-identical: Windows is feeding a mono E.A.R.S. input copied to both channels.

    Two real capsules never agree sample for sample, even in a quiet room; digital silence
    (both zero) says nothing either way and is left out.
    """
    live = [(a, b) for a, b in zip(left, right) if a or b]
    return len(live) >= SAMPLE_RATE // 10 and sum(a == b for a, b in live) >= 0.99 * len(live)


def analyze(cfg: dict, noise_wav: Path, golden_l_wav: Path, golden_r_wav: Path) -> dict:
    """Readings and the four checks. Bench problems become FAIL with the reason in "problemas"."""
    corr = {ch: cfg["spl_offset_db"] - raw_at(cfg["raw"][ch], TONE_HZ) for ch in ("L", "R")}

    def spl(dbfs: float, ch: str) -> float:
        return round(dbfs + corr[ch], 1)

    problems = []
    noise = {"L": None, "R": None}
    golden = {"L": None, "R": None}
    noise_dbfs = {}
    noise_tone = {}
    noise_samples = {}
    diagnostics = []
    try:
        nl, nr = read_channels(noise_wav)
        noise_samples = {"L": nl, "R": nr}
        for ch, samples in noise_samples.items():
            dbfs, peak = level(samples)
            noise_dbfs[ch] = (round(dbfs, 2), round(peak, 2))   # db_chart.py baseline: unweighted
            noise[ch] = spl(a_weighted_dbfs(samples, SAMPLE_RATE), ch)
            noise_tone[ch] = tone_dbfs(samples, SAMPLE_RATE)
            diagnostics.append(f"ruido {ch}: sin ponderar {dbfs:.1f} dBFS, banda 1 kHz {noise_tone[ch]:.1f} dBFS")
    except BadRecording as e:
        problems.append(str(e))
    missing_tone = []
    for ch, path in (("L", golden_l_wav), ("R", golden_r_wav)):
        try:
            left, right = read_channels(path)
            samples = left if ch == "L" else right
            dbfs, peak = level(samples)
            tone = tone_dbfs(samples, SAMPLE_RATE)
            diagnostics.append(f"golden {ch}: sin ponderar {dbfs:.1f} dBFS, tono 1 kHz {tone:.1f} dBFS")
            if peak >= CLIP_PEAK_DBFS:
                problems.append(f"Golden {ch}: saturacion ({peak:.1f} dBFS); revise volumen y ganancia del E.A.R.S.")
            if ch in noise_tone and tone - noise_tone[ch] < TONE_MIN_SNR_DB:
                missing_tone.append(ch)
            golden[ch] = spl(tone, ch)
        except BadRecording as e:
            problems.append(str(e))
    # Digital silence everywhere reads as a quiet room, so CHECK 1 alone would pass a dead input.
    ears_silent = (len(missing_tone) == 2 and len(noise_dbfs) == 2
                   and all(v[0] < SILENT_INPUT_DBFS for v in noise_dbfs.values()))
    mono = len(noise_samples) == 2 and same_signal(noise_samples["L"], noise_samples["R"])
    if mono:
        problems.append("El E.A.R.S. graba en mono (izquierdo y derecho son la misma senal), asi no se puede "
                        "comparar L y R: en Windows, Sonido > Grabacion > E.A.R.S. > Propiedades > Opciones "
                        "avanzadas, elija 2 canales, 48000 Hz, y use la entrada estereo del E.A.R.S.")
    if ears_silent:
        problems.append("El E.A.R.S. no esta grabando (solo silencio digital): revise en Windows que su nivel de "
                        "grabacion este al 100% y sin silencio, y que sea el E.A.R.S. configurado en esta estacion")
    else:
        problems += [f"Golden {ch}: no se detecto el tono de 1 kHz; revise que la Golden Unit este "
                     "encendida, conectada a la salida elegida y sin silencio" for ch in missing_tone]

    if any(v is not None and v >= NOISE_MAX_SPL for v in noise.values()):
        for ch, samples in noise_samples.items():
            bands = [(fc, spl(dbfs, ch)) for fc, dbfs in octave_dbfs(samples, SAMPLE_RATE)]
            loudest = max(bands, key=lambda band: band[1])
            diagnostics.append(f"ruido {ch} por octava (dBA): "
                               + "  ".join(f"{fc:g}Hz {v:.0f}" for fc, v in bands))
            diagnostics.append(f"ruido {ch} dominado por {loudest[0]:g} Hz: {noise_source(loudest[0])}")
    tone_db = cfg["golden_tono_dbfs"]
    if None not in golden.values() and not any(p.startswith("Golden") for p in problems):
        mean = (golden["L"] + golden["R"]) / 2
        if abs(mean - GOLDEN_TARGET_SPL) > 0.5:
            wanted = round(tone_db + GOLDEN_TARGET_SPL - mean, 1)
            low, high = GOLDEN_TONE_RANGE
            diagnostics.append(
                f"para centrar la Golden en {GOLDEN_TARGET_SPL:g} dB SPL: golden_tono_dbfs = {wanted:g} (ahora {tone_db:g})"
                if low <= wanted <= high else
                f"para centrar la Golden en {GOLDEN_TARGET_SPL:g} dB SPL faltan {GOLDEN_TARGET_SPL - mean:+.1f} dB: "
                f"ajuste golden_volume_pct (golden_tono_dbfs ya esta en su limite)")

    diff = None if None in golden.values() else round(abs(golden["L"] - golden["R"]), 1)
    checks = [
        ("CHECK 1 Ruido de fondo", f"L {noise['L']} / R {noise['R']} dBA", f"< {NOISE_MAX_SPL:g}",
         None not in noise.values() and max(noise.values()) < NOISE_MAX_SPL and not ears_silent),
        ("CHECK 2 Golden L 1 kHz", f"{golden['L']} dB SPL", f"{GOLDEN_MIN_SPL:g}-{GOLDEN_MAX_SPL:g}",
         golden["L"] is not None and GOLDEN_MIN_SPL <= golden["L"] <= GOLDEN_MAX_SPL),
        ("CHECK 3 Golden R 1 kHz", f"{golden['R']} dB SPL", f"{GOLDEN_MIN_SPL:g}-{GOLDEN_MAX_SPL:g}",
         golden["R"] is not None and GOLDEN_MIN_SPL <= golden["R"] <= GOLDEN_MAX_SPL),
        ("CHECK 4 Diferencia L-R", f"{diff} dB", f"<= {BALANCE_MAX_DB:g}",
         diff is not None and diff <= BALANCE_MAX_DB and not mono),
    ]
    return {"noise": noise, "noise_dbfs": noise_dbfs, "golden": golden, "diff": diff,
            "checks": checks, "problems": problems, "diagnostics": diagnostics}


def input_problems(input_name: str | None, os_rate: int | None, level_pct: int | None = None) -> list[str]:
    """E.A.R.S. settings the calibration files depend on, from what LevelTest saw."""
    problems = []
    if level_pct is not None and level_pct < 0:
        problems.append("Windows tiene el E.A.R.S. silenciado; quite el silencio y deje el nivel de grabacion al 100%")
    elif level_pct is not None and level_pct != 100:
        problems.append(f"Windows tiene el nivel de grabacion del E.A.R.S. en {level_pct}%; debe estar al 100% y sin silencio")
    gain = re.search(r"Gain:\s*(\d+)\s*dB", input_name or "", re.IGNORECASE)
    if gain and int(gain.group(1)) != EARS_GAIN_DB:
        problems.append(f"E.A.R.S. con ganancia {gain.group(1)} dB; los archivos de calibracion son para {EARS_GAIN_DB} dB")
    if os_rate and os_rate != SAMPLE_RATE:
        problems.append(f"Windows tiene el E.A.R.S. a {os_rate} Hz; configurelo a {SAMPLE_RATE} Hz")
    return problems


def append_record(row: dict) -> None:
    if RECORD_FILE.exists() and RECORD_FILE.stat().st_size:
        with RECORD_FILE.open(encoding="utf-8-sig", newline="") as f:
            header = next(csv.reader(f), [])
        if header != RECORD_FIELDS:
            # Columns changed between versions: keep the old record whole, start a new one.
            RECORD_FILE.replace(RECORD_FILE.with_name(f"registro_calibracion_anterior_{datetime.now():%Y%m%d_%H%M%S}.csv"))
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


def ears_calibration_note(cfg: dict) -> str:
    """Which E.A.R.S. calibration this attempt used, for the screen and the record."""
    if cfg["ears_serial"] != EARS_AVERAGE:
        how = "detectado por Windows" if cfg["ears_detected"] else "fijado en config.json"
        return f"calibracion propia del E.A.R.S. {cfg['ears_serial']} ({how})"
    level, balance = cfg["ears_uncertainty"]
    return (f"E.A.R.S. no identificado: calibracion comun de {len(ears_units())} unidades "
            f"(error posible hasta {level:g} dB por lado y {balance:g} dB en L-R)")


def fmt(value) -> str:
    return "" if value is None else f"{value:.1f}"


def run_attempt(cfg: dict, args, now: datetime) -> int:
    result = analyze(cfg, Path(args.ruido), Path(args.golden_l), Path(args.golden_r))
    result["problems"] = input_problems(args.entrada, args.frecuencia_os, args.nivel_entrada) + result["problems"]
    passed = not result["problems"] and all(ok for *_, ok in result["checks"])
    shift, start = current_shift(cfg["turnos"], now)
    verdict = "PASS" if passed else "FAIL"

    notes = ["SPL estimado (spl_offset_db sin medir)"] if cfg["spl_offset_estimated"] else []
    ears_note = ears_calibration_note(cfg)
    notes.append(ears_note)
    detail = "; ".join(notes + result["problems"] + [f"{name} fuera de limite"
                                                     for name, _, _, ok in result["checks"] if not ok])
    try:
        append_record({
            "Fecha": now.strftime("%Y-%m-%d"), "Hora": now.strftime("%H:%M:%S"), "Turno": shift,
            "Estación": cfg["estacion"], "ID del miniDSP EARS": cfg["ears_serial"],
            "ID de la Golden Unit": cfg["golden_unit_id"],
            "Ruido L (dBA)": fmt(result["noise"]["L"]), "Ruido R (dBA)": fmt(result["noise"]["R"]),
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
    print(f"Nota: {ears_note}")
    print(f"Golden Unit: volumen {cfg['golden_volume_pct']}%, tono {cfg['golden_tono_dbfs']:g} dBFS")
    for line in result["diagnostics"]:
        print(f"  {line}")
    print(f"RESULTADO: {verdict} - turno {shift}, intento {args.intento}")
    return 0 if passed else 1


def main(argv: list[str] | None = None, now: datetime | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--estado", action="store_true")
    p.add_argument("--info", action="store_true")
    p.add_argument("--configurar", action="store_true")
    p.add_argument("--ruido")
    p.add_argument("--golden-l")
    p.add_argument("--golden-r")
    p.add_argument("--empleado", default="")
    p.add_argument("--comentarios", default="")
    p.add_argument("--intento", type=int, default=1)
    p.add_argument("--entrada", help="input device name as LevelTest saw it")
    p.add_argument("--frecuencia-os", type=int, help="sample rate Windows has for the E.A.R.S.")
    p.add_argument("--nivel-entrada", type=int, help="Windows recording level of the E.A.R.S., percent; -1 = muted")
    args = p.parse_args(argv)
    now = now or datetime.now()
    if args.configurar:
        return configure()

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
        print(json.dumps({k: cfg[k] for k in ("estacion", "ears_serial", "ears_detected", "golden_unit_id",
                                                     "golden_volume_pct", "golden_tono_dbfs")}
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
