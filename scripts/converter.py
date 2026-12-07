import json
import urllib.request
import xml.etree.ElementTree as ET
import argparse
from datetime import datetime, timezone
import os
import sys
from pathlib import Path

PENDING_DIR = Path('pendientes')

def load_config():
    cfg = {}
    for base in (Path(__file__).resolve().parent, Path.cwd()):
        p = base / "config.json"
        if p.exists():
            try:
                cfg.update(json.loads(p.read_text(encoding="utf-8")))
            except Exception:
                pass
            break
    return cfg

CONFIG = load_config()

API_ENDPOINT = os.getenv('AZURE_API_ENDPOINT') or CONFIG.get('endpoint') or ''
if not API_ENDPOINT:
    print("[WARNING] No API endpoint configured. Set endpoint in scripts/config.json or AZURE_API_ENDPOINT env var.")

def get_username():
    return os.environ.get('USERNAME') or "tester1"

DEFAULTS = {
    "Username": get_username(),
    "StartTime": None,
    "EndTime": None,
    "Contract": "10083",
    "MachineName": "AudioTester",
    "TestArea": "MEXICALI_R2",
    "Program": "HP_MXLR2",
    "dbType": "",
}

# Subtest names matching test results.
# Appended entries keep existing TestIDNumber values stable for the backend.
SUBTESTS = [
    "distorsion", "left_dbfs", "left_peak", "right_dbfs", "right_peak",
    "balance", "volume", "clipping", "bluetooth", "play_pausa",
    "anterior", "siguiente", "subir_volumen", "bajar_volumen", "resultado_mic",
    "deteccion_senal", "audio_fail"
]

def load_json(path):
    """Load JSON file with UTF-8 encoding."""
    with open(path, 'r', encoding='utf-8') as f:
        return json.load(f)

def current_timestamp():
    return datetime.now(timezone.utc).strftime('%Y-%m-%d %H:%M:%S')

def build_xml(data):
    root = ET.Element('DataWipeResultV2')
    xdoc = ET.SubElement(root,'xDoc')
    rec = ET.SubElement(xdoc,'record')

    ET.SubElement(rec,'SerialNumber').text = str(data.get('serial',''))
    ET.SubElement(rec,'PartNumber').text = ''
    start_time = data.get('StartTime') or DEFAULTS['StartTime'] or current_timestamp()
    end_time = data.get('EndTime') or DEFAULTS['EndTime'] or start_time
    ET.SubElement(rec,'StartTime').text = start_time
    ET.SubElement(rec,'EndTime').text = end_time
    ET.SubElement(rec,'MachineName').text = DEFAULTS['MachineName']

    overall = 'PASS'
    for k,v in data.items():
        if k!='serial' and isinstance(v,str) and v.upper() in ('FAIL','PEND'):
            overall='FAIL'
            break
    ET.SubElement(rec,'Result').text = overall
    ET.SubElement(rec,'TestArea').text = DEFAULTS['TestArea']
    ET.SubElement(rec,'CellNumber').text = ''
    ET.SubElement(rec,'Program').text = DEFAULTS['Program']
    ET.SubElement(rec,'MiscInfo').text = ''
    ET.SubElement(rec,'MACAddress').text = ''
    ET.SubElement(rec,'Msg').text = ''
    ET.SubElement(rec,'LogFile').text = ''
    ET.SubElement(rec,'Username').text = str(data.get('Username') or DEFAULTS['Username'])
    ET.SubElement(rec,'OrderNumber').text = ''
    ET.SubElement(rec,'UploadTime').text = ''
    ET.SubElement(rec,'Contract').text = DEFAULTS['Contract']
    ET.SubElement(rec,'FileReference').text = ''
    ET.SubElement(rec,'FailureReference').text = ''
    ET.SubElement(rec,'FailureNumber').text = ''
    ET.SubElement(rec,'ErrItem').text = ''
    ET.SubElement(rec,'TestAreaOrig').text = ''
    ET.SubElement(rec,'BatteryHealthGrade').text = ''
    ET.SubElement(rec,'LogFileStatus').text = ''

    for idx,name in enumerate(SUBTESTS, start=1):
        if name not in data:
            continue
        st = ET.SubElement(rec,'subtest')
        ET.SubElement(st,'TestIDNumber').text = str(idx)
        ET.SubElement(st,'TestName').text = name
        ET.SubElement(st,'TestDesc').text = ''
        ET.SubElement(st,'StartTime').text = ''
        ET.SubElement(st,'EndTime').text = ''
        val = data[name]
        if isinstance(val, str):
            ET.SubElement(st,'Result').text = val
            ET.SubElement(st,'ErrorMessage').text = ''
            ET.SubElement(st,'ResultMessage').text = ''
        else:
            ET.SubElement(st,'Result').text = 'PASS'
            ET.SubElement(st,'ErrorMessage').text = ''
            ET.SubElement(st,'ResultMessage').text = str(val)

    ET.SubElement(root,'dbType').text = DEFAULTS['dbType']
    ET.SubElement(root,'servicename').text = ''
    ET.SubElement(root,'accesstoken').text = ''
    return root

def pretty_with_ns(elem):
    ET.indent(elem, space='    ')
    xml = ET.tostring(elem, encoding='unicode')
    xml = '<?xml version="1.0" ?>\n' + xml
    ns = 'http://winit/webservices/'
    xml = xml.replace('<DataWipeResultV2>', f'<ns0:DataWipeResultV2 xmlns:ns0="{ns}">')
    xml = xml.replace('</DataWipeResultV2>', '</ns0:DataWipeResultV2>')
    xml = xml.replace('<xDoc>', '<ns0:xDoc>').replace('</xDoc>','</ns0:xDoc>')
    xml = xml.replace('<dbType>','<ns0:dbType>').replace('</dbType>','</ns0:dbType>')
    xml = xml.replace('<servicename>','<ns0:servicename>').replace('</servicename>','</ns0:servicename>')
    xml = xml.replace('<accesstoken>','<ns0:accesstoken>').replace('</accesstoken>','</ns0:accesstoken>')
    return xml

def save(xml_str,path):
    with open(path,'w',encoding='utf-8') as f:
        f.write(xml_str)

def upload(xml_str):
    """Return None on success, or the error text."""
    if not API_ENDPOINT:
        return 'no API endpoint configured (see config.json)'
    headers = {'Content-Type':'application/xml'}
    req = urllib.request.Request(API_ENDPOINT, data=xml_str.encode('utf-8'), headers=headers, method='POST')
    try:
        with urllib.request.urlopen(req, timeout=15) as r:
            r.read()
            return None
    except Exception as exc:
        return str(exc)

def save_pending(xml_str, serial):
    PENDING_DIR.mkdir(exist_ok=True)
    stamp = datetime.now().strftime('%Y%m%d_%H%M%S')
    path = PENDING_DIR / f'{serial or "sin_serial"}_{stamp}.xml'
    save(xml_str, path)
    return path

def retry_pending():
    """Upload XMLs left by earlier failed runs. Returns the number still pending."""
    left = 0
    for path in sorted(PENDING_DIR.glob('*.xml')):
        error = upload(path.read_text(encoding='utf-8'))
        if error is None:
            path.unlink()
            print(f'Subido: {path.name}')
        else:
            left += 1
            print(f'Sigue pendiente: {path.name} ({error})')
    return left

def run():
    parser = argparse.ArgumentParser()
    parser.add_argument('--input', default='final_results.json')
    parser.add_argument('--output', default='final_results_converted.xml')
    parser.add_argument('--no-upload', action='store_true', help='skip API upload')
    parser.add_argument('--no-save', action='store_true')
    parser.add_argument('--retry-pending', action='store_true',
                        help='only re-upload XMLs saved in pendientes/')
    args = parser.parse_args()

    if args.retry_pending:
        sys.exit(1 if retry_pending() else 0)

    data = load_json(args.input)

    xml_elem = build_xml(data)
    xml_str = pretty_with_ns(xml_elem)

    if not args.no_save:
        save(xml_str, args.output)

    if not args.no_upload:
        error = upload(xml_str)
        if error is None:
            print('Upload status: OK')
        else:
            path = save_pending(xml_str, data.get('serial'))
            print('Upload status: FAILED')
            print('Upload error:', error)
            print('Guardado para reintentar:', path)
            sys.exit(1)

if __name__=='__main__':
    run()
