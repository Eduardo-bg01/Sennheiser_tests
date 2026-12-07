# Sennheiser_tests

Automated test bench for Sennheiser headphone refurbishing. A Windows batch
orchestrator runs a sequence of .NET test apps against each unit (operator
listening checks, Bluetooth controls, and an automatic level measurement via a
miniDSP E.A.R.S. coupler), aggregates the verdicts, and uploads a single XML
result to the cloud API.

## Test pipeline

```
run.bat
  |
  |-- [daily] Ambient calibration (LevelTest /CALIBRATION=1) -> calibracion.txt
  |
  |-- AskForSerial2 ............ serial.txt
  |-- BluetoothHeadphoneTest ... Prueba_*.txt   (controls + device model)
  |-- AudioTest ................ hearingPassResults.txt ("True"/"False")
  |       - operator says "No"  -> FAIL is recorded, pipeline continues,
  |                               unit fails in the final XML
  |-- [HD/IE models only] LevelTest
  |       |- plays audioSweep through the headphones
  |       |- records the E.A.R.S. coupler mics -> recorded.wav
  |       |- db_chart.py -> results.json (+ signal-presence verdict)
  |       '- red on-screen warning if only ambient noise was captured
  |
  |-- getFinalResults.py ....... final_results.json
  '- converter.py .............. XML upload (overall PASS/FAIL)
```

## Quick start

1. **Install .NET 9 SDK** from https://aka.ms/dotnet/download
2. **Build all projects** from the repo root:
   ```powershell
   batch\build-all.bat
   ```
   This compiles all test apps to `.exe` files in `bin\` and copies `scripts\config.json` to `bin\scripts\`.
3. **Run the full sequence**:
   ```powershell
   bin\run.bat
   ```
   Enter the serial when prompted, or pre-create `bin\serial.txt` and set `SKIP_SERIAL_PROMPT=1`.

### Environment variables

| Variable | Default | Effect |
|---|---|---|
| `RUN_MICROPHONE` | `0` | `1` enables MicroTestCloud (disabled for all models by default). |
| `QUICK_AUDIO` | auto (`1` unless mic test enabled) | Shortens the audio clip to ~7 s. |
| `SKIP_SERIAL_PROMPT` | unset | `1` uses existing `serial.txt` instead of the prompt app. |
| `MAX_RETRIES` / `RETRY_DELAY` | `5` / `2` | Retry policy for each test stage. |
| `AZURE_API_ENDPOINT` | from `config.json` | Overrides the upload endpoint. |

## Daily ambient calibration

Once per day, per machine, `run.bat` measures what the station hears when
**nothing** is playing. That baseline is what makes "the ears are only hearing
ambient noise" detectable automatically.

- **Trigger**: at startup, if `calibracion.txt` is missing, corrupt, or its
  `date` field is not today's PC date.
- **Operator steps**: select the E.A.R.S. input, click *Iniciar calibración*,
  and **leave the couplers empty** while it records 30 seconds. No audio is played.
- **Output** (`calibracion.txt`, next to the other result files):
  ```json
  {
    "date": "2026-08-20",
    "time": "09:15:00",
    "left_dbfs": -52.1,
    "left_peak": -30.2,
    "right_dbfs": -51.8,
    "right_peak": -29.9
  }
  ```
- **Force a recalibration** any time (bench moved, hardware swapped): delete `calibracion.txt`.
- If calibration is cancelled or refused, `run.bat` stops (code 8): there is no
  testing without today's baseline. It is refused when a channel has no signal
  (E.A.R.S. unplugged) or the room is louder than -30 dBFS (music, mic gain).

> The baseline is written by LevelTest running with `CALIBRATION=1`; run.bat sets
> this automatically. Do not launch it manually unless you know why.

## Signal presence detection ("are we hearing anything at all?")

Every normal LevelTest run passes `calibracion.txt` to `db_chart.py`, which
computes per channel:

| Metric | Formula | Catches |
|---|---|---|
| SNR over room | `dbfs − baseline_dbfs` | nothing playing: measured ≈ ambient |
| Crest factor | `peak_dbfs − dbfs` | sparse clicks over silence (ambient shape) |
| Absolute floor | `dbfs` | dead rig / silent capture |

The measurement has **no signal** when ANY channel trips one of:

| Check | Threshold | Constant |
|---|---|---|
| Below absolute floor | `< −30 dBFS` | `SIGNAL_MIN_DBFS` |
| Too peaky (ambient-like) | `crest > 20 dB` | `SIGNAL_MAX_CREST_DB` |
| Not enough above room | `SNR < 6 dB` | `SIGNAL_MIN_SNR_DB` |

Thresholds live at the top of `scripts/db_chart.py`. They are provisional —
calibrate them against known-good units after a week of real data.

No signal usually means the headphone is not seated, not plugged in, or plays
on another output, so LevelTest discards the measurement and asks the operator
to fix it and repeat. On the second no-signal measurement in a row it asks
whether the headphone is really seated and connected: **Sí** keeps the
measurement and the unit fails `deteccion_senal`; **No** discards it again.

A sanity warning is printed if the ambient baseline itself is louder than
−30 dBFS (background music, mic gain too high, or a bad E.A.R.S. connection).

## AudioTest verdict handling

AudioTest writes `hearingPassResults.txt` containing `True` or `False`
(operator's call). `run.bat` reads the **content**, not just the file's existence:

- `True` → continue normally.
- `False` → `[AUDIO] FAILED por operador`; the pipeline still runs the remaining
  tests, but the verdict survives and the unit fails downstream.
- File missing (crash/cancelled) → retried up to `MAX_RETRIES`.
- Bench problem (no audio devices, audio cannot start) → AudioTest writes
  nothing and says the unit was not evaluated; `run.bat` reopens it. The unit is
  never failed for a bench problem. Closing or cancelling yourself is a `False`.

`getFinalResults.py` maps the file to `distorsion` and additionally emits
`audio_fail = FAIL` so the uploaded XML carries a dedicated failing subtest.

RS models test several inputs in one session; the file is `True` only if
**every** input passed.

## Result files

### `results.json` (per-run, produced by db_chart.py)

```json
{
  "measurements": [
    { "channel": "Left",  "rms": 0.0207, "dbfs": -33.66, "dbspl": null,
      "peak_dbfs": -6.34, "crest_db": 27.32, "duration_sec": 40.0 },
    ...
  ],
  "signal_present": false,
  "signal_reason": "Left: factor cresta 27.3 dB > 20 dB (...); ..."
}
```

### `final_results.json` (aggregated)

| Field | Source | Values |
|---|---|---|
| `serial` | serial.txt | text |
| `distorsion` | hearingPassResults.txt | PASS / FAIL / N/A |
| `audio_fail` | derived | present only when `distorsion == FAIL` |
| `left_dbfs`, `left_peak`, `right_dbfs`, `right_peak` | results.json | numbers |
| `balance` | \|L−R\| ≤ 2 dB (HD/IE), ≤ 3 dB (other models) | PASS / FAIL |
| `volume` | −30 ≤ dbfs ≤ −10 (N/A for HD 400U, HD 550/560S/569/599/600/650/660S and IE*; values still displayed without a pass/fail icon) | PASS / FAIL / N/A |
| `clipping` | peak < -0.1 dBFS | PASS / FAIL |
| `deteccion_senal` | results.json `signal_present` + operator verdict | PASS / FAIL |
| `bluetooth`, `play_pausa`, `anterior`, `siguiente`, `subir_volumen`, `bajar_volumen` | Prueba_*.txt | PASS / FAIL / N/A |
| `resultado_mic` | MicroTest_*.txt | PASS / FAIL / N/A |
| `StartTime`, `EndTime` | tiempo1/tiempo2.txt | UTC timestamps |

### Overall PASS/FAIL rule

`converter.py` marks the record **FAIL** if any string-valued field equals
`FAIL` or `PEND`. `N/A` is neutral by design (model-exempt or disabled tests). Numeric
fields are informational; their pass/fail logic lives in `getFinalResults.py`.
A button row missing or unreadable in `Prueba_*.txt` counts as `FAIL`.

Missing data never passes: no `hearingPassResults.txt` or no `Prueba_*.txt` is a
FAIL, and no `results.json` is a FAIL when LevelTest ran for the model
(`--require-levels`, set by `run.bat`). Without a serial nothing is uploaded.

### Level rules (`getFinalResults.py`, mirrored on the LevelTest screen)

| Check | FAIL when |
|---|---|
| `balance` | Left and right differ by more than **2 dB** for HD/IE models, **3 dB** for any other model. The family rule is the same as run.bat's: `(HD|IE)` followed by a digit in the model name. A report without a model name gets the 2 dB limit. |
| `clipping` | Peak is at or above **-0.1 dBFS** (recorded audio cannot exceed 0 dBFS, so near full scale means it was cut off). |
| `deteccion_senal` | Operator rejected the audio, the operator confirmed "no audio" twice in LevelTest (`signal_present` false or missing), or a channel is missing or at/below **-100 dBFS**. |

Bench problems never become a unit verdict. LevelTest discards the measurement
(no `results.json`), tells the operator what to fix, and repeats when:

- a channel is at or below -100 dBFS: the E.A.R.S. is unplugged, off or not selected;
- the peak reaches -0.1 dBFS: the E.A.R.S. was overloaded. LevelTest lowers the
  volume by 10 points (down to 40%) and asks for a repeat. IE models are up to
  26 dB more sensitive than HD 600-class models, so this is expected for them;
- there is no signal (see above), until the operator confirms it on the second try.

The FAIL rules in `getFinalResults.py` only apply if such data reaches it anyway.

### Audio devices and volume

- LevelTest records from the input and plays to the output chosen on its first
  screen, and remembers both in `leveltest_dispositivos.txt`. With no remembered
  output the operator must pick one.
- `run.bat` decides the volume per model (`AUDIO_VOLUME`: 85%, RS 95%;
  `LEVEL_VOLUME`: 85%). AudioTest and LevelTest apply it with
  `VolumeHelper.exe <percent> "<device name>"` to the output they play to, not
  to the Windows default device. If that fails the operator is asked to set it by hand.

### Model selection

- Jack: no model is preselected; *Iniciar* stays disabled until one is chosen.
- Bluetooth/USB: a name that matches a registered model exactly starts the test.
  A name that only contains a registered model (for example a renamed device)
  asks the operator to confirm the model and its button list. A name that
  matches nothing is refused: register the model in `Deviceprofileregistry.cs`.

### When run.bat stops

Any stage that keeps failing after `MAX_RETRIES`, a missing app, or no serial
shows a "PRUEBA DETENIDA" banner and waits for a key. The unit is **not**
registered; fix the cause and test the unit again.

### When the upload fails

`converter.py` saves the XML to `pendientes\<serial>_<time>.xml` and exits with
code 1. `run.bat` shows a warning, pauses, and exits with code 7. At the start of
the next run, every file in `pendientes\` is uploaded again and deleted once
it succeeds.

If the server refuses the record itself (HTTP 400, 413, 415 or 422), resending
cannot help: the XML goes to `pendientes\rechazados\`, `converter.py` exits
with code 2 and `run.bat` stops with code 9. Every run warns while that folder
has files. 401, 403, 404, 408, 429 and 5xx are treated as station or server
problems and stay pending.

Every server reply is appended to `subidas.log`. The service's success body is
not documented, so for now any HTTP 2xx counts as uploaded. If `getFinalResults.py` fails, `run.bat` stops with code 6 and the
unit is **not** registered: retest it.

## Scripts

| Script | Purpose |
|---|---|
| `batch/build-all.bat` | Builds all apps to `bin\` (Release). |
| `batch/run.bat` | Orchestrates calibration + full test sequence, cleanup, aggregation, upload. |
| `scripts/db_chart.py` | WAV analysis: RMS/peak/crest per channel, JSON out, optional `--baseline calibracion.txt`, optional PNG chart. |
| `scripts/getFinalResults.py` | Aggregates raw outputs into `final_results.json`. |
| `scripts/converter.py` | `final_results.json` → XML (`DataWipeResultV2`) + API upload. Stdlib only. |
| `scripts/test_signal_detection.py` | Self-checks for signal detection, level analysis and the converter. |
| `scripts/test_pipeline.py` | Smoke and contract tests for the whole result path (see Testing). |

## Testing

Run all of these before deploying a build to a station. GitHub Actions runs the
same set on Windows on every push (`.github/workflows/tests.yml`).

```
python3 scripts/test_signal_detection.py
python3 scripts/test_pipeline.py
dotnet test tests/FunctionalButtonTest.Tests
```

What they protect:

- **Station runs:** `getFinalResults.py` + `converter.py` run as real processes on
  generated unit files: every button row failing, unfinished tests, missing
  files, bad serials, level and microphone results. Missing data must end as FAIL.
- **Contracts:** the button report layout is pinned by
  `tests/fixtures/Prueba_golden.txt`. The C# test checks that `TestSession`
  writes it, the Python test checks that `getFinalResults.py` reads it. Renaming
  a test row, changing step order or moving a `TestIDNumber` fails a test.
- **run.bat:** CRLF endings, labels, unescaped `)` inside blocks, cleanup of every
  result file, calibration cleanup, Python error checks, and every PowerShell
  snippet is parsed and the model routing (LevelTest / RS volume) is executed for
  each model the app knows. These need PowerShell; set `REQUIRE_ALL=1` to make a
  missing PowerShell a failure instead of a skip.
- **C# logic:** model lookup, step-to-result mapping, pass/fail and report saving.

When you add a model to `DeviceProfileRegistry`, also add it to `MODEL_ROUTING`
in `scripts/test_pipeline.py` with its LevelTest and RS decision; the tests fail
until you do.

If the report layout changes on purpose, regenerate the golden file with
`UPDATE_GOLDEN=1 dotnet test tests/FunctionalButtonTest.Tests` and review the diff.

## Site configuration

Per-machine settings live in `scripts/config.json` (not tracked in git;
`build-all.bat` copies it to `bin\scripts\`):

```json
{
  "endpoint": "https://.../api/DataWipeResult?code=...",
  "machine_name": "AudioTester",
  "contract": "10083",
  "test_area": "MEXICALI_R2",
  "program": "HP_MXLR2"
}
```

`AZURE_API_ENDPOINT` takes precedence over `endpoint`. Without either, the
converter saves the XML but skips the upload with a warning.

## Included apps

- `apps/pruebasAudifonos/AskForSerial2` – serial entry dialog.
- `apps/pruebasAudifonos/AudioTest` – operator listening check (writes `hearingPassResults.txt`).
- `apps/pruebasAudifonos/LevelTest` – automatic sweep/record level test; also runs the daily ambient calibration (`CALIBRATION=1`).
- `apps/FunctionalButtonTest` – Bluetooth controls test.
- `apps/MicroTestCloud` – microphone test (disabled by default).

## Requirements

- Windows 10/11 with .NET 9 SDK (WinForms apps).
- Python 3.9+ on PATH (`python`) for aggregation, analysis, and upload.
- miniDSP E.A.R.S. coupler (stereo USB input) and a working output device.
- matplotlib (optional) for `resultado.png`.

## Troubleshooting

| Symptom | Likely cause / fix |
|---|---|
| Red "no se está detectando suficiente audio" banner | Headphones not playing or not seated on the couplers; check Windows output device and volume. |
| `deteccion_senal: FAIL` but audio audibly plays | Baseline stale or thresholds too tight — recalibrate, then tune constants in `db_chart.py`. |
| Calibration warning about loud ambient | Background music, mic gain too high, or E.A.R.S. disconnected. Fix before testing. |
| Unit uploaded as FAIL unexpectedly | Inspect `final_results.json`: some subtest is exactly `FAIL` (including `deteccion_senal` / `audio_fail`). |
| Upload status: FAILED (no endpoint) | Set `endpoint` in `scripts/config.json` or `AZURE_API_ENDPOINT`. |
| Files piling up in `pendientes\` | Station cannot reach the API. They upload automatically once it can. |
| Files in `pendientes\rechazados\` | The server refused those records. Check `subidas.log` for its answer before resending. |
| "Modelo no registrado" | The Bluetooth/USB name matches no model in `Deviceprofileregistry.cs`. Add it there. |
| LevelTest "Señal saturada" at 40% | E.A.R.S. input gain too high. |
