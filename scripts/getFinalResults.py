#!/usr/bin/env python3
"""
Aggregate test results from multiple output files into final_results.json.
Consolidates audio measurements, device tests, and microphone results.
"""
import argparse
import glob
import json
import os
import re
import sys
from datetime import datetime, timezone

# File patterns
FILE_PATTERN_SERIAL = "serial*"
FILE_PATTERN_AUDIO = "hearingPass*"
FILE_PATTERN_RESULTS = "results.json"
FILE_PATTERN_BLUETOOTH = "Prueba_*"
FILE_PATTERN_MICROPHONE = "MicroTest_*"
FILE_PATTERN_TIME_START = "tiempo1.txt"
FILE_PATTERN_TIME_END = "tiempo2.txt"

# Audio measurement thresholds
# L/R difference in dB at which balance FAILS (2.09 passes, 2.1 fails). HD/IE use the
# tighter limit, as does a unit with no model name (fail-closed). Same family rule
# as run.bat and LevelTest.
BALANCE_DB_HD_IE = 2.1
BALANCE_DB_OTHER = 3.6
HD_IE_FAMILY = re.compile(r"(HD|IE)[0-9]")
# PCM can't exceed full scale, so a peak within 0.1 dB of it means the signal was cut off.
CLIPPING_THRESHOLD = -0.1  # dBFS - peak at or above this is clipping
# Room noise is around -52 dBFS; at or below this the E.A.R.S. channel carries no signal.
DEAD_CHANNEL_DBFS = -100

# Test result constants
RESULT_PASS = "PASS"
RESULT_FAIL = "FAIL"
RESULT_TRUE = "True"

# Row names in Prueba_*.txt (TestSession.BuildRecords) -> result field
BT_FIELDS = {
    "Conexión Bluetooth": "bluetooth",
    "Play / Pausa": "play_pausa",
    "Anterior": "anterior",
    "Siguiente": "siguiente",
    "Subir Volumen": "subir_volumen",
    "Bajar Volumen": "bajar_volumen",
}
BT_RESULT_TOKENS = ("PASS", "FAIL", "N/A", "PEND")

# Microphone result field name
MIC_FIELD_RESULT = "Resultado"

LEVEL_RESULT_FIELDS = ["left_dbfs", "left_peak", "right_dbfs", "right_peak", "balance", "volume", "clipping", "deteccion_senal"]

def first_match(pattern):
    """Return first file matching glob pattern, or None."""
    matches = glob.glob(pattern)
    return matches[0] if matches else None

def read_text_file(path):
    """Read text file with fallback encodings."""
    encodings = ["utf-8", "cp1252", "latin-1"]
    for enc in encodings:
        try:
            with open(path, "r", encoding=enc) as f:
                return f.read().lstrip("\ufeff")
        except UnicodeDecodeError:
            continue
    # Last resort: ignore errors
    with open(path, "r", encoding="utf-8", errors="ignore") as f:
        return f.read().lstrip("\ufeff")

def read_ms_file(path):
    """Read millisecond timestamp from file."""
    if os.path.exists(path):
        try:
            with open(path, "r") as f:
                txt = f.read().strip()
                if txt.isdigit():
                    return int(txt)
        except Exception:
            pass
    return None

def parse_bluetooth_results(filepath):
    """Read the six button results. A missing or unreadable row counts as FAIL."""
    results = {field: RESULT_FAIL for field in BT_FIELDS.values()}
    for line in read_text_file(filepath).splitlines():
        row = line.strip()
        for name, field in BT_FIELDS.items():
            if row.startswith(name):
                tokens = [t for t in row[len(name):].split() if t in BT_RESULT_TOKENS]
                if tokens:
                    results[field] = tokens[0]
    return results

def parse_device_name(filepath):
    """'Dispositivo : <name>' line of Prueba_*.txt, or '' if absent."""
    for line in read_text_file(filepath).splitlines():
        if line.strip().startswith("Dispositivo") and ":" in line:
            return line.split(":", 1)[1].strip()
    return ""

def balance_limit_db(device_name):
    norm = re.sub(r"[^A-Za-z0-9]", "", device_name or "").upper()
    if not norm or HD_IE_FAMILY.search(norm):
        return BALANCE_DB_HD_IE
    return BALANCE_DB_OTHER

def parse_mic_result(filepath):
    """MicroTest writes 'Resultado : PASÓ | FALLÓ | No definido | N/A'."""
    for line in read_text_file(filepath).splitlines():
        if MIC_FIELD_RESULT in line and ":" in line:
            value = line.split(":", 1)[1].strip().upper()
            if value.startswith("PAS"):
                return RESULT_PASS
            if value == "N/A":
                return "N/A"
    return RESULT_FAIL

def analyze_audio_levels(measurements, balance_db=BALANCE_DB_HD_IE):
    """Analyze audio measurements for balance, clipping and a live signal on both channels.

    Limits are applied to the raw values, as LevelTest does on screen; only the stored
    numbers are rounded. Rounding first made the record disagree with the screen near a limit.
    """
    results = {}
    left_dbfs = None
    right_dbfs = None
    left_peak = None
    right_peak = None

    for m in measurements:
        if m["channel"] == "Left":
            left_dbfs, left_peak = m["dbfs"], m["peak_dbfs"]
            results["left_dbfs"] = round(left_dbfs, 2)
            results["left_peak"] = round(left_peak, 2)
        elif m["channel"] == "Right":
            right_dbfs, right_peak = m["dbfs"], m["peak_dbfs"]
            results["right_dbfs"] = round(right_dbfs, 2)
            results["right_peak"] = round(right_peak, 2)

    if left_dbfs is not None and right_dbfs is not None:
        diff = abs(right_dbfs - left_dbfs)
        results["balance"] = RESULT_PASS if diff < balance_db else RESULT_FAIL


    if left_peak is not None and right_peak is not None:
        peak = max(left_peak, right_peak)
        results["clipping"] = RESULT_PASS if peak < CLIPPING_THRESHOLD else RESULT_FAIL

    # Missing or silent channel: nothing was measured, so it can never pass.
    if left_dbfs is None or right_dbfs is None or min(left_dbfs, right_dbfs) <= DEAD_CHANNEL_DBFS:
        results["deteccion_senal"] = RESULT_FAIL
    
    return results

def main():
    """Generate final_results.json from test output files."""
    parser = argparse.ArgumentParser()
    parser.add_argument("--some", action="store_true",
                        help="build-some variant: fill missing tests with N/A")
    parser.add_argument("--require-levels", action="store_true",
                        help="LevelTest ran for this model: missing results.json is a FAIL")
    parser.add_argument("--require-mic", action="store_true",
                        help="MicroTest ran: a missing report is a FAIL")
    args = parser.parse_args()
    missing = "N/A" if args.some else "SKIPPED"

    final_results = {}

    # Sin serial no hay a quien registrar el resultado: detener (run.bat lo reporta).
    serialfile = first_match(FILE_PATTERN_SERIAL)
    serial = read_text_file(serialfile).strip() if serialfile else ""
    if not serial:
        print("ERROR: serial.txt missing or empty", file=sys.stderr)
        sys.exit(1)
    final_results["serial"] = serial

    # La prueba auditiva es obligatoria: sin resultado cuenta como FAIL.
    audiofile = first_match(FILE_PATTERN_AUDIO)
    audio_result = read_text_file(audiofile).strip() if audiofile else ""
    final_results["distorsion"] = RESULT_PASS if audio_result == RESULT_TRUE else RESULT_FAIL

    # Dedicated failing subtest so an operator-rejected unit is visible in the XML
    # even if other fields end up N/A. converter.py flips the overall result on it.
    if final_results["distorsion"] == RESULT_FAIL:
        final_results["audio_fail"] = RESULT_FAIL
    
    # Read Bluetooth control test (also provides the device model)
    btfile = first_match(FILE_PATTERN_BLUETOOTH)

    # Read audio level measurements
    if os.path.exists(FILE_PATTERN_RESULTS):
        results_text = read_text_file(FILE_PATTERN_RESULTS)
        results = json.loads(results_text)
        device = parse_device_name(btfile) if btfile else ""
        audio_analysis = analyze_audio_levels(results.get("measurements", []), balance_limit_db(device))
        # LevelTest only keeps a no-audio measurement when the operator confirmed
        # it as a unit failure; anything other than an explicit True is a FAIL.
        if results.get("signal_present") is not True:
            audio_analysis["deteccion_senal"] = RESULT_FAIL
        # Otherwise deteccion_senal mirrors the operator's AudioTest verdict.
        if audio_analysis.get("deteccion_senal") != RESULT_FAIL:
            audio_analysis["deteccion_senal"] = final_results["distorsion"]
        # LevelTest solo corre para HD/IE (run.bat), que no tienen control de volumen.
        audio_analysis["volume"] = "N/A"
        final_results.update(audio_analysis)
        # OBA station (run.bat ESTACION_OBA=1): a 0 dBFS peak is ignored, as in LevelTest.
        if os.environ.get("ESTACION_OBA") == "1":
            final_results["clipping"] = "N/A"
    elif args.require_levels:
        for field in LEVEL_RESULT_FIELDS:
            final_results[field] = RESULT_FAIL
        final_results["volume"] = "N/A"
    elif args.some:
        for field in LEVEL_RESULT_FIELDS:
            final_results[field] = missing
    else:
        final_results["balance"] = missing
        final_results["volume"] = missing
        final_results["clipping"] = missing
    
    # La prueba de botones es obligatoria: sin reporte, cada fila cuenta como FAIL.
    if btfile:
        final_results.update(parse_bluetooth_results(btfile))
    else:
        for field in BT_FIELDS.values():
            final_results[field] = RESULT_FAIL

    micfile = first_match(FILE_PATTERN_MICROPHONE)
    if micfile:
        final_results["resultado_mic"] = parse_mic_result(micfile)
    elif args.require_mic:
        final_results["resultado_mic"] = RESULT_FAIL
    else:
        final_results["resultado_mic"] = missing
    
    # Add timestamps if available
    try:
        t1 = read_ms_file(FILE_PATTERN_TIME_START)
        t2 = read_ms_file(FILE_PATTERN_TIME_END)
        if t1 is not None:
            final_results['StartTime'] = datetime.fromtimestamp(t1 / 1000.0, tz=timezone.utc).strftime('%Y-%m-%d %H:%M:%S')
        if t2 is not None:
            final_results['EndTime'] = datetime.fromtimestamp(t2 / 1000.0, tz=timezone.utc).strftime('%Y-%m-%d %H:%M:%S')
    except Exception:
        # Best-effort: if timestamp parsing fails, continue without timestamps
        pass
    
    # Write results
    with open("final_results.json", "w") as f:
        json.dump(final_results, f, indent=4)
    
    print("final_results.json generated successfully")

if __name__ == "__main__":
    main()
