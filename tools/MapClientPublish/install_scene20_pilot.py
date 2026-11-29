"""Update an already registered 31040 bank. Never writes database/core/map files."""
from pathlib import Path
import argparse, datetime, hashlib, json, shutil, xml.etree.ElementTree as ET
from compile_scene20_stream import compile_stream

def install(scene, client):
    scene, client = Path(scene).resolve(), Path(client).resolve()
    document = json.loads(scene.read_text(encoding='utf-8-sig'))
    if document.get('destinationMapId') != 31040 or document.get('sourceMapId') != 173277701:
        raise ValueError('Esta prueba solo permite el mapa 31040 ya instalado.')
    bank = client/'clips/map20/31040'
    registry = ET.parse(client/'clips/map20/registry.xml').getroot()
    if not any(n.tag == 'map' and n.get('id') == '31040' and n.get('path') == 'clips/map20/31040/' for n in registry):
        raise ValueError('El cliente no tiene registrado el piloto 31040.')
    baseline = bank/'scene20-installed.json'
    if not baseline.exists():
        raise ValueError('Falta la referencia verificada del MapData del piloto.')
    reference = json.loads(baseline.read_text(encoding='utf-8'))
    output = scene.parent/'Publicacion-local/31040'
    compile_stream(scene, output, 'clips/map20/31040/assets.swf')
    digest = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
    if digest(output/'MapData-candidato.txt') != reference['mapDataSha256']:
        raise ValueError('Las celdas han cambiado. Se detiene la publicacion para no alterar el movimiento.')
    files = sorted(output.glob('*.swf'))
    expected = set(reference['swfNames'])
    if {p.name for p in files} != expected:
        raise ValueError('Los identificadores graficos han cambiado; esta prueba solo admite mover piezas existentes.')
    backup = scene.parent/'Respaldos-cliente'/datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f')
    backup.mkdir(parents=True)
    for p in files: shutil.copy2(bank/p.name, backup/p.name)
    changes = [p for p in files if digest(p) != digest(bank/p.name)]
    def replace(source, target):
        temporary = target.with_name(target.name+'.scene20-tmp')
        shutil.copy2(source, temporary); temporary.replace(target)
    try:
        for p in changes: replace(p, bank/p.name)
        if any(digest(p) != digest(bank/p.name) for p in files):
            raise IOError('No se ha podido verificar la copia.')
    except BaseException:
        for p in files: replace(backup/p.name,bank/p.name)
        raise
    report = {'mapId':31040,'changedFiles':len(changes),'backup':str(backup),
              'databaseModified':False,'mapDataModified':False,'coreModified':False,
              'sceneSha256':digest(scene),'client':str(client)}
    (backup/'PUBLICACION.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
    return report

if __name__ == '__main__':
    parser=argparse.ArgumentParser();parser.add_argument('scene');parser.add_argument('--client',required=True)
    args=parser.parse_args();print(json.dumps(install(args.scene,args.client),indent=2))
