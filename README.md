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
  |-- [each shift] Station release: CHECK 1-4 with the Golden Unit
  |       (LevelTest CALIBRATION=1 + calibracion_turno.py)
  |       -> registro_calibracion.csv (every attempt), calibracion.txt (PASS)
  |
  |-- AskForSerial2 ............ serial.txt
  |-- BluetoothHeadphoneTest ... Prueba_*.txt   (model + button results)
  |       - unregistered Bluetooth/USB model -> refused, nothing is tested
  |-- AudioTest ................ hearingPassResults.txt ("True"/"False")
  |       - operator says "No"  -> FAIL is recorded, pipeline continues,
  |                               unit fails in the final XML
  |       - RS models: one listening pass per input of the base
  |-- [HD/IE models only] LevelTest
  |       |- plays audioSweep on the chosen output (volume set by VolumeHelper)
  |       |- records the chosen E.A.R.S. input -> recorded.wav
  |       |- db_chart.py -> results.json (+ signal-presence verdict)
  |       '- bench problem (dead E.A.R.S., clipping, no audio) -> discarded, repeat
  |
  |-- getFinalResults.py ....... final_results.json
  '- converter.py .............. XML upload (overall PASS/FAIL), pendientes\ on failure
```

## Quick start

1. **Install the .NET 9 SDK** from https://aka.ms/dotnet/download on the PC that
   builds (it also builds the apps that target .NET 8). Each `.exe` carries its
   own .NET, so a station that only runs `bin\` needs no .NET installed.
2. **Build all projects** from the repo root:
   ```powershell
   batch\build-all.bat
   ```
   This publishes each app as one `.exe` in `bin\`, with its sounds next to it
   (`bin\audio\`, `bin\PistaAudio\`, `bin\karmaPolice.wav`), and copies `scripts\`
   to `bin\scripts\` without the developer tests. `bin\scripts\config.json` comes
   from `scripts\config.json` when you have one; otherwise the first build starts
   it from `scripts\config.example.json` and later builds leave it alone.
   It asks nothing. The calibration takes the station name from the PC name,
   the E.A.R.S. calibration from the unit Windows reports, or a common curve for
   all units in `scripts\ears\` (see "E.A.R.S. units" below), and records the
   Golden Unit ID as "sin registrar". To set real values, add `estacion`,
   `ears_serial` or `golden_unit_id` to the `calibracion` section of
   `scripts\config.json` (or run `python scripts\calibracion_turno.py --configurar`)
   and build again.
3. **Run the full sequence**:
   ```powershell
   bin\run.bat
   ```
   Enter the serial when prompted, or pre-create `bin\serial.txt` and set `SKIP_SERIAL_PROMPT=1`.

### OBA station

```powershell
batch\build-all.bat oba
```
Builds the same programs, with the same names, into `bin-oba\`. Copy that whole
folder to the OBA PC and run `run.bat` from it. The `estacion_oba.txt` file
next to `run.bat` puts it in OBA mode:

- Every test on every model: buttons, audio, microphone, and levels (non-HD/IE
  models included: connect the headset by cable to the E.A.R.S.). For a unit
  that won't get a microphone test, the operator presses **EL DISPOSITIVO NO
  TIENE MICROFONO** in MicroTest, and the result records `N/A`.
- No per-shift Golden Unit calibration. `calibracionGolden.bat` is not included.
- Nothing is sent to Plus. Each unit's result is saved to
  `resultados_oba\<serial>_<time>.json`.

A normal `build-all.bat` deletes `estacion_oba.txt`, so a production station
never skips calibration or the upload.

### Environment variables

| Variable | Default | Effect |
|---|---|---|
| `RUN_MICROPHONE` | `0` | `1` enables MicroTestCloud (disabled for all models by default). |
| `QUICK_AUDIO` | auto (`1` unless mic test enabled) | Shortens the audio clip to ~7 s. |
| `SKIP_SERIAL_PROMPT` | unset | `1` uses existing `serial.txt` instead of the prompt app. |
| `MAX_RETRIES` / `RETRY_DELAY` | `5` / `2` | Retry policy for each test stage. |
| `AZURE_API_ENDPOINT` | from `config.json` | Overrides the upload endpoint. |

`run.bat` also sets `DEVICE_NAME`, `DEVICE_MAC`, `AUDIO_VOLUME`, `LEVEL_VOLUME`
and `CALIBRATION` for the apps it starts. They are not settings: run.bat
overwrites them.

## Registered models

What each model is tested for. Bluetooth/USB names must match what Windows
shows; jack models are picked by the operator from a list.

| Model (as registered) | Connection | Buttons tested | AudioTest | LevelTest |
|---|---|---|---|---|
| Momentum 4 | Bluetooth | Play/Pause, Anterior, Siguiente, Vol+, Vol− | 85% | no |
| Momentum TW 4 | Bluetooth | Play/Pause, Anterior, Siguiente, Vol+, Vol− | 85% | no |
| ACCENTUM | Bluetooth | Play/Pause, Vol+, Vol− | 85% | no |
| ACCENTUM PLUS | Bluetooth | Play/Pause, Anterior, Siguiente, Vol+, Vol− | 85% | no |
| HDB 630 | Bluetooth | Play/Pause, Anterior, Siguiente, Vol+, Vol− | 85% | no |
| Headphones (HD 400U) / HD 400U | USB-C or jack list | Play/Pause | 85% | yes, 2 dB |
| HD 550 / 560S / 569 / 599 / 600 / 650 / 660S2 | Jack | none | 85% | yes, 2 dB |
| IE 200 / 600 / 900 | Jack | none | 85% | yes, 2 dB |
| HDR 175 | Jack list | none | 85% | no |
| RS 195 | Jack list | none | 95%, inputs Óptico + Analógico | no |
| RS 255 / RS 275 | Jack list | none | 95%, inputs USB + Óptico + Analógico, HDMI asked | no |
| RS 120-W (and any other RS) | Jack list | none | 95%, inputs Óptico + Analógico, HDMI asked | no |

Every RS session ends with a 60 s audio-modes check. Routing comes from the
model name: `(HD|IE)` + digit runs LevelTest, a name starting with `RS` gets
95% and the RS flow.

To add a model: add it to `DeviceProfileRegistry` (`apps/FunctionalButtonTest/Deviceprofileregistry.cs`)
and to `MODEL_ROUTING` in `scripts/test_pipeline.py`; the tests fail until both agree.

**Known gaps** (from the manufacturer manuals, not yet decided):

- ACCENTUM has track controls on its music button (2 presses next, 3 previous); they are not tested.
- HD 400U has the same 2/3-press next/previous on its remote; not tested. HD 569 has an inline
  remote; the HD jack group tests no buttons.
- HDB 630 through its BTD 700 dongle shows as "BTD 700" and is refused as unregistered.
- ACCENTUM True Wireless shows as "ACCENTUM TW": the station asks to confirm it as ACCENTUM,
  and the operator must answer **No**.

## Shift calibration (station release)

Customer requirement ("Tooling Calibration"): at the start of every shift,
before any unit is tested, the station is checked with the Golden Unit (a
known-good unit: an HDB 630 over Bluetooth or an HD 660S2 by cable) and the E.A.R.S. Production is blocked until it passes.

| Check | What | Limit |
|---|---|---|
| CHECK 1 | Background noise, 10 s, nothing on the E.A.R.S. | L and R < 40 dBA |
| CHECK 2 | Golden Unit (Bluetooth or cable), 1 kHz tone on the left side | 79–83 dB SPL |
| CHECK 3 | Same, right side | 79–83 dB SPL |
| CHECK 4 | Balance | \|L − R\| ≤ 2 dB |

- **Trigger**: every `run.bat` start runs `calibracion_turno.py --estado`. It
  passes only if `calibracion.txt` holds a PASS from the shift running now, for
  this station, E.A.R.S. and Golden Unit. Otherwise LevelTest opens in
  calibration mode (`CALIBRATION=1`).
- **Operator steps**: choose the Golden Unit's output (HDB 630 "Headphones" over
  Bluetooth, or the jack for the HD 660S2), type the employee number (and
  comments if any), then follow the prompts. The E.A.R.S. serial and Golden
  Unit ID are shown on screen; nothing has to be confirmed. Only E.A.R.S. inputs are listed. A Bluetooth
  output in hands-free mode ("Headset", mono) is refused, because it cannot play
  L and R separately. The app sets `golden_volume_pct` on every channel
  (balance centred) and unmutes it. It also sets the E.A.R.S. recording level in Windows to
  100% and unmutes it (LevelTest does the same before every production test),
  and fails the attempt if Windows keeps it lower. If CHECK 1 and both tones come
  back as digital silence, the result says "El E.A.R.S. no esta grabando" and
  CHECK 1 fails too, because a dead input would otherwise read as a quiet room.
- **Mono E.A.R.S. input**: Windows can offer the E.A.R.S. (shown as "E.A.R.S" or
  "EARS") in mono. Then L and R are one signal and CHECK 4 compares a channel
  with itself. The calibration lists only stereo E.A.R.S. inputs, LevelTest
  picks a stereo one by default, and the script fails any attempt whose noise
  recording has sample-identical L and R ("El E.A.R.S. graba en mono"). Fix: Sound >
  Recording > E.A.R.S. > Properties > Advanced: 2 channel, 48000 Hz.
- **E.A.R.S. units**: units move between PCs, so each attempt picks the
  calibration in this order:
  1. `"ears_serial": "860-xxxx"` in the `calibracion` section of
     `scripts\config.json`, if set.
  2. The unit Windows reports. The calibration asks Windows (read-only) for the
     E.A.R.S. USB device IDs and uses that unit's own RAW files when exactly one
     known serial appears. The screen and the record name the serial.
  3. Otherwise a **common curve**: at every frequency, halfway between the
     highest and lowest value of all units in `scripts\ears\` (860-2747, 860-5174,
     860-5179, 860-5180, 860-5181, 860-5194, 860-5195, 860-5196). Halfway keeps
     the worst unit as close as possible: at 1 kHz the error is at most 1.1 dB
     per side and 1.8 dB in L-R (860-5195), against 1.8 / 2.1 dB with a plain
     average. Records show "promedio", and every attempt prints this error.

  The release is tied to the serial used. If a different unit is plugged in
  during the shift, the station asks for a new calibration. A new unit: add
  its folder and build.
- **On demand**: `bin\calibracionGolden.bat` runs the same calibration without
  testing a unit, for example after swapping the Golden Unit or the E.A.R.S. It
  ends by showing whether the station is released.
- **FAIL**: the station stays blocked. The operator repeats from CHECK 1; from
  the second FAIL on, the screen says to notify the technician. Never change
  limits or volume to force a PASS. If LevelTest is closed without a PASS,
  `run.bat` stops with code 8.
- **Record**: every attempt, PASS or FAIL, is appended to
  `registro_calibracion.csv` (Excel-ready): Fecha, Hora, Turno, Estación, ID del
  miniDSP EARS, ID de la Golden Unit, Ruido L/R, SPL Golden L/R, Diferencia L-R,
  Resultado general, Número de empleado, Comentarios, Intento, Detalle. If the
  file cannot be written (open in Excel), the attempt is not released.
- **Release file** `calibracion.txt` (JSON) is written only on PASS and deleted
  on FAIL. Its `left_dbfs`/`right_dbfs` (the CHECK 1 noise floor) are also the
  baseline for signal-presence detection below.

### How dB SPL is computed

`dB SPL = dBFS + spl_offset_db − RAW(1 kHz)` per channel.

- **CHECK 1** is A-weighted (dBA). Unweighted, building rumble below 100 Hz
  dominates. The first station run read 89 dB with nothing on the E.A.R.S., and
  no room passes 40 dB that way. **Confirm dBA with the customer.**
- **CHECK 2/3** measure only the 1 kHz component (0.1 s Hann blocks), so
  rumble and noise don't add to the tone. If the 1 kHz band is not at least
  20 dB above the same band in CHECK 1, the attempt fails with "no se detecto el
  tono", meaning the Golden Unit played nothing, played on another output, or is muted.
- Every attempt also prints the unweighted and 1 kHz levels of each recording
  (dBFS) for troubleshooting. When CHECK 1 fails it also prints the noise per
  octave band (dBA) and names the loudest band: 31.5-125 Hz points to 60 Hz hum,
  air conditioning or a vibrating bench; 250 Hz-4 kHz to noise in the area.

- `RAW(1 kHz)` comes from the miniDSP calibration files of that exact E.A.R.S.
  (`scripts/ears/<serial>/L_RAW_<serial>.txt`, `R_RAW_...`). They are
  downloaded from miniDSP by serial number. The script refuses a file whose
  header names another serial. They are valid only with the E.A.R.S. at
  **18 dB gain** and Windows set to **48 kHz**; the script fails the attempt
  if LevelTest sees anything else.
- `spl_offset_db` converts dBFS to dB SPL for this E.A.R.S. on this PC. Measure
  it once per E.A.R.S. (and again after changing gain or PC) with REW, using
  miniDSP's SPL procedure: load the L RAW file in REW, play a 1 kHz tone into the
  left capsule, and read REW's dB SPL and the dBFS of the same signal.
  `spl_offset_db = REW dB SPL − dBFS` (RAW L at 1 kHz is 0.0 dB for 860-2747).
  **Not measured yet:** while `spl_offset_db` is missing from the config, the
  script uses 122.4 dB, read off the REW screenshot in the miniDSP manual. That
  is an estimate for a different unit, so every record gets "SPL estimado" in
  *Detalle* and the screen says so.
- `golden_volume_pct` (default 50) is the Windows volume for the Golden Unit, and
  `golden_tono_dbfs` (default -6, range -60 to -1) is the tone's peak level. Tune
  only `golden_tono_dbfs`: a change of N dB moves the reading by exactly N dB,
  while Windows volume steps depend on the headphone. When the Golden is off
  81 dB SPL, the result prints the value that centres it. Set it once, after
  `spl_offset_db` is measured, then leave both fixed.

Limits are constants at the top of `calibracion_turno.py` because they are the
customer's, not station settings.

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

CHECK 1 of the shift calibration keeps the room under 40 dB SPL, far below
what the absolute floor above would confuse with a headphone.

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
| `balance` | \|L−R\| < 2.1 dB (HD/IE), < 3.6 dB (other models) | PASS / FAIL |
| `volume` | always N/A: LevelTest only runs for HD/IE, which have no volume check (L/R levels are still shown without a pass/fail icon) | N/A |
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
| `balance` | Left and right differ by **2.1 dB or more** for HD/IE models, **3.6 dB or more** for any other model (2.09 and 3.59 pass). The family rule is the same as run.bat's: `(HD\|IE)` followed by a digit in the model name. A report without a model name gets the 2 dB limit. |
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

Every stop shows a banner and waits for a key. Unless the table says otherwise
the unit is **not** registered: fix the cause and test the unit again.

| Exit code | Meaning |
|---|---|
| 0 | Unit tested and uploaded. |
| 1 | An app is missing (run `build-all.bat`) or there is no serial. |
| 2 | AudioTest gave no result after `MAX_RETRIES`. |
| 3 | BluetoothHeadphoneTest saved no report after `MAX_RETRIES`. |
| 4 | MicroTestCloud saved no report after `MAX_RETRIES`. |
| 5 | LevelTest saved no measurement after `MAX_RETRIES`. |
| 6 | `getFinalResults.py` failed (for example an empty serial). |
| 7 | Tested, but the upload failed: the record waits in `pendientes\` and is retried on the next run. |
| 8 | The station is not released for this shift: the calibration failed, was closed, or is not configured. |
| 9 | Tested, but the server rejected the record: it is in `pendientes\rechazados\`. |

### No connection to Plus yet

With no `endpoint` (and no `AZURE_API_ENDPOINT`), `converter.py` does not try to
upload. It prints a debug block in the CMD window: the exact XML it would POST
to Plus and the replies it expects (2xx registered, 400/413/415/422 rejected,
401/403/404/408/429/5xx or a 15 s timeout retried). Use that block to request
the API. The record is saved in `pendientes\` and the run ends normally (exit
code 3 from the converter, 0 from `run.bat`). Once the endpoint is configured,
the next run uploads everything waiting in `pendientes\`.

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
not documented, so for now any HTTP 2xx counts as uploaded.

A timeout after the server already accepted a record leaves it pending, so it
can be uploaded twice. Whether that creates a duplicate depends on the backend.

### Files kept between runs

`run.bat` deletes every per-unit file at the start of a run. These stay:

| File | Written by | Purpose |
|---|---|---|
| `calibracion.txt` | calibracion_turno.py | Release for the current shift (PASS only) and room baseline. |
| `registro_calibracion.csv` | calibracion_turno.py | Every shift-calibration attempt. Keep it: it is the release record. |
| `calib_*.wav` | LevelTest (calibration) | Recordings of the last calibration attempt. |
| `calibracion_dispositivos.txt` | LevelTest (calibration) | Last E.A.R.S. input and Golden Unit output used. |
| `leveltest_dispositivos.txt` | LevelTest | Last E.A.R.S. input and headphone output used. |
| `pendientes\*.xml` | converter.py | Records waiting to be uploaded. |
| `pendientes\rechazados\*.xml` | converter.py | Records the server refused. |
| `subidas.log` | converter.py | Every server reply. |

## Scripts

| Script | Purpose |
|---|---|
| `batch/build-all.bat` | Builds all apps to `bin\` (Release). |
| `batch/run.bat` | Orchestrates calibration + full test sequence, cleanup, aggregation, upload. |
| `batch/calibracionGolden.bat` | Shift calibration with the Golden Unit on demand (copied to `bin\`). |
| `scripts/db_chart.py` | WAV analysis: RMS/peak/crest per channel, JSON out, optional `--baseline calibracion.txt`, optional PNG chart. |
| `scripts/calibracion_turno.py` | Shift calibration: limits, dB SPL from the E.A.R.S. calibration files, release record, `--estado` for run.bat. |
| `scripts/test_calibracion.py` | Self-checks for the shift calibration. |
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
python3 scripts/test_calibracion.py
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
- **Level rules:** balance per model family, clipping, dead channels and
  no-signal, from hand-made `results.json` files and from generated WAV recordings.
- **Upload:** a local HTTP server checks that failed uploads are kept and retried,
  rejected ones are set aside, and no saved record is ever overwritten.
- **App source checks:** LevelTest uses the chosen devices and thresholds equal
  to the Python ones, bench problems record no verdict, AudioTest sets the volume
  on its output, and no jack model is preselected.
- **Shift calibration:** each CHECK fails on its own, limits at the edges, bench
  problems (44.1 kHz, wrong gain, clipping, missing recording) fail the attempt,
  every attempt is recorded, a FAIL revokes the release, the next shift needs a
  new one, and nothing is released when the record cannot be written.
- **C# logic:** model lookup (exact, confirm, refuse), step-to-result mapping,
  pass/fail and report saving.

If the report layout changes on purpose, regenerate the golden file with
`UPDATE_GOLDEN=1 dotnet test tests/FunctionalButtonTest.Tests` and review the diff.

## Site configuration

Per-machine settings live in `scripts/config.json`. It is not in git because it
holds the Plus endpoint and its key; start it from `scripts/config.example.json`.
`build-all.bat` copies it to `bin\scripts\`. Every key is optional:

```json
{
  "endpoint": "https://.../api/DataWipeResult?code=...",
  "machine_name": "AudioTester",
  "contract": "10083",
  "test_area": "MEXICALI_R2",
  "program": "HP_MXLR2",
  "calibracion": {
    "estacion": "AUDIO-01",
    "golden_unit_id": "GU-HDB630-01",
    "turnos": { "1": "06:00" }
  }
}
```

Without a `calibracion` section the station uses the PC name, the E.A.R.S.
calibration chosen as in "E.A.R.S. units", and "sin registrar" for the Golden
Unit. Add `"ears_serial": "860-xxxx"` only on a PC that keeps one unit; it
overrides detection and the common curve. `spl_offset_db` and
`golden_volume_pct` are optional for now (see "How dB SPL is computed").

`turnos` are shift start times; a release lasts until the next start. The plant
runs one shift, 06:00–15:30, which is the default: the first run after 06:00
asks for the calibration, and overtime after 15:30 stays released.

`AZURE_API_ENDPOINT` takes precedence over `endpoint`. Without either, the
converter saves the XML but skips the upload with a warning.

## Included apps

- `apps/pruebasAudifonos/AskForSerial2` – serial entry dialog.
- `apps/pruebasAudifonos/AudioTest` – operator listening check (writes `hearingPassResults.txt`).
- `apps/pruebasAudifonos/LevelTest` – automatic sweep/record level test; with `CALIBRATION=1` it runs the shift calibration instead.
- `apps/FunctionalButtonTest` – Bluetooth controls test.
- `apps/MicroTestCloud` – microphone test (disabled by default).

## Requirements

- Windows 10/11. Building needs the .NET 9 SDK; the stations run the
  self-contained `.exe` files and need no .NET installed.
- Python 3.9+ on PATH (`python`) for aggregation, analysis, and upload.
- miniDSP E.A.R.S. (stereo USB input) at 18 dB gain, set to 48 kHz in Windows, with its calibration files in `scripts/ears/`.
- Golden Unit (HDB 630) paired over Bluetooth for the shift calibration.
- matplotlib (optional) for `resultado.png`.

## Troubleshooting

| Symptom | Likely cause / fix |
|---|---|
| LevelTest "Sin audio" | Headphone not seated on the couplers, not plugged in, or a different output is selected. |
| "Sin audio" on known-good units | Thresholds too tight: tune the constants in `db_chart.py`. |
| "Sin señal del E.A.R.S." | E.A.R.S. unplugged, off, or not the selected input. |
| Shift calibration CHECK 1 fails | Room too loud, or something resting on the E.A.R.S. Fix it and repeat from CHECK 1. |
| CHECK 2/3 fail on both sides | Golden Unit not seated, volume changed on the headset, or `spl_offset_db` measured with another gain/PC. |
| "Calibración no configurada" | Fill the `calibracion` section of `scripts/config.json` and copy the E.A.R.S. files to `scripts/ears/`. |
| "No se pudo ajustar el volumen" | VolumeHelper found no output with that name. Set the volume by hand; check that `VolumeHelper.exe` is next to the apps. |
| Unit uploaded as FAIL unexpectedly | Inspect `final_results.json`: some subtest is exactly `FAIL` (including `deteccion_senal` / `audio_fail`). |
| Upload status: FAILED (no endpoint) | Set `endpoint` in `scripts/config.json` or `AZURE_API_ENDPOINT`. |
| Files piling up in `pendientes\` | Station cannot reach the API. They upload automatically once it can. |
| Files in `pendientes\rechazados\` | The server refused those records. Check `subidas.log` for its answer before resending. |
| "Modelo no registrado" | The Bluetooth/USB name matches no model in `Deviceprofileregistry.cs`. Add it there. |
| LevelTest "Señal saturada" at 40% | E.A.R.S. input gain too high. |
