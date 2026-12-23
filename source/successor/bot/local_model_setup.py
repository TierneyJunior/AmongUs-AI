"""Explicit candidate inspection/download. Importing never performs I/O."""
from __future__ import annotations
import argparse, hashlib, json, math, re, time
from pathlib import Path
from urllib.request import HTTPRedirectHandler, Request, ProxyHandler, build_opener
from urllib.parse import urlsplit

MODEL='qwen3:4b'
SMALL_MODEL='qwen3:0.6b'
MODELS=(SMALL_MODEL,MODEL)
# Measured manifests and total config + layer bytes reported by local Ollama.
SMALL_MANIFEST='7df6b6e09427a769808717c0a93cadc4ae99ed4eb8bf5ca557c90846becea435'
LARGE_MANIFEST='359d7dd4bcdab3d86b87d73ac27966f4dbb9f5efdfcc75d34a8764a09474fae7'
REVIEWED_BYTES={SMALL_MODEL:522653767, MODEL:2497293931}

def selected_model(model):
    if type(model) is not str or model not in MODELS:
        raise ValueError('unsupported setup model')
    return model

def reviewed_manifest(model):
    return SMALL_MANIFEST if selected_model(model) == SMALL_MODEL else LARGE_MANIFEST

def reviewed_identity(model,manifest_sha):
    return (type(model) is str and model in MODELS and type(manifest_sha) is str
            and manifest_sha == reviewed_manifest(model))

def reviewed_inventory_row(model, row):
    """Match the local service's metadata. This cannot verify installed files."""
    return (type(row) is dict and reviewed_identity(model, row.get('digest'))
            and row.get('name', row.get('model')) == model and row.get('model', model) == model
            and type(row.get('size')) is int and row['size'] == REVIEWED_BYTES[model]
            and row.get('remote_model', '') == '' and row.get('remote_host', '') == '')

def model_url(model):
    return 'https://ollama.com/library/'+selected_model(model)

REGISTRY='https://registry.ollama.ai/v2/library/qwen3/'
MAX_MANIFEST=65536
MAX_DOWNLOAD=8*1024**3

def digest(raw):return hashlib.sha256(raw).hexdigest()
def canonical(value):return json.dumps(value,sort_keys=True,separators=(',',':')).encode()
def strict_json(raw):
    def pairs(items):
        result={}
        for key,value in items:
            if key in result:raise ValueError('duplicate JSON key')
            result[key]=value
        return result
    def constant(_):raise ValueError('nonfinite JSON value')
    def finite_float(text):
        value = float(text)
        if not math.isfinite(value):raise ValueError('nonfinite JSON value')
        return value
    return json.loads(raw,object_pairs_hook=pairs,parse_constant=constant,parse_float=finite_float)
def blob(row):
    if type(row) is not dict or type(row.get('size')) is not int or not 0<row['size']<=MAX_DOWNLOAD:
        raise ValueError('invalid blob size')
    if type(row.get('digest')) is not str or not re.fullmatch(r'sha256:[0-9a-f]{64}',row['digest']):
        raise ValueError('invalid blob digest')
    return {'digest':row['digest'],'bytes':row['size'],'mediaType':row.get('mediaType')}
def make_plan(manifest_raw,license_raw,destination,*,model=MODEL):
    if len(manifest_raw)>MAX_MANIFEST or len(license_raw)>65536:raise ValueError('metadata limit')
    if not reviewed_identity(model,digest(manifest_raw)):raise ValueError('unreviewed model manifest')
    m=strict_json(manifest_raw)
    if type(m) is not dict or type(m.get('schemaVersion')) is not int or m['schemaVersion']!=2:raise ValueError('manifest schema')
    layers=m.get('layers')
    if type(layers) is not list or not 1<=len(layers)<=16:raise ValueError('layer limit')
    rows=[blob(m.get('config'))]+[blob(x) for x in layers]
    if m.get('mediaType')!='application/vnd.docker.distribution.manifest.v2+json' or rows[0]['mediaType']!='application/vnd.docker.container.image.v1+json':
        raise ValueError('unsupported manifest/config type')
    if len({x['digest'] for x in rows})!=len(rows):raise ValueError('duplicate blob')
    kinds=[x['mediaType'] for x in rows[1:]]
    allowed={'application/vnd.ollama.image.'+x for x in ('model','license','template','params')}
    if any(x not in allowed for x in kinds) or kinds.count('application/vnd.ollama.image.model')!=1 or kinds.count('application/vnd.ollama.image.license')!=1:
        raise ValueError('unsupported model layers')
    license_row=next(x for x in rows if x['mediaType']=='application/vnd.ollama.image.license')
    if len(license_raw)!=license_row['bytes'] or 'sha256:'+digest(license_raw)!=license_row['digest']:
        raise ValueError('license hash mismatch')
    if b'Apache License' not in license_raw[:512] or b'Version 2.0' not in license_raw[:512]:raise ValueError('unsupported license')
    total=sum(x['bytes'] for x in rows)
    if total>MAX_DOWNLOAD:raise ValueError('model download budget')
    if type(destination) is not str or not destination or len(destination)>1024:raise ValueError('destination')
    result={'schemaVersion':1,'model':model,'license':'Apache-2.0',
        'licenseUrl':model_url(model),'manifestSha256':digest(manifest_raw),
        'downloadBytes':total,'destination':destination,'blobs':rows,
        'inferenceVerified':False,'hardwareCapacityVerified':False}
    return {**result,'planSha256':digest(canonical(result))}

class HttpsRedirect(HTTPRedirectHandler):
    def redirect_request(self,request,fp,code,message,headers,newurl):
        parsed=urlsplit(newurl)
        if parsed.scheme!='https' or not parsed.hostname or parsed.username is not None or parsed.password is not None:
            raise ValueError('insecure metadata redirect')
        return super().redirect_request(request,fp,code,message,headers,newurl)

def https_get(url,limit):
    parsed=urlsplit(url)
    if parsed.scheme!='https' or not parsed.hostname or parsed.username is not None or parsed.password is not None:
        raise ValueError('insecure metadata URL')
    opener=build_opener(ProxyHandler({}),HttpsRedirect())
    with opener.open(Request(url,headers={'Accept':'application/vnd.docker.distribution.manifest.v2+json'}),timeout=20) as r:
        if not r.url.startswith('https://'):raise ValueError('insecure redirect')
        raw=r.read(limit+1)
    if len(raw)>limit:raise ValueError('metadata response limit')
    return raw

def _inspect_direct(destination,*,model=MODEL):
    """Worker-only network phase. Parent owns its whole deadline and cleanup."""
    tag=selected_model(model).split(':')[1]
    raw=https_get(REGISTRY+'manifests/'+tag,MAX_MANIFEST)
    if not reviewed_identity(model,digest(raw)):raise ValueError('unreviewed model manifest')
    m=strict_json(raw)
    if type(m) is not dict or type(m.get('layers')) is not list or not 1<=len(m['layers'])<=16 or any(type(x) is not dict for x in m['layers']):
        raise ValueError('manifest layers')
    licenses=[x for x in m.get('layers',[]) if x.get('mediaType')=='application/vnd.ollama.image.license']
    if len(licenses)!=1:raise ValueError('license layer')
    row=blob(licenses[0]);license_raw=https_get(REGISTRY+'blobs/'+row['digest'],65536)
    return make_plan(raw,license_raw,str(Path(destination).resolve()),model=model)

def inspect(destination,*,model=MODEL,timeout_seconds=40,cancel=None):
    from model_metadata_inspection import inspect_plan
    return inspect_plan(destination,model=model,timeout_seconds=timeout_seconds,cancel=cancel)[0]

def download(plan,accepted_sha,*,service_guard=None,cancel=None,timeout_seconds=600,port=11434):
    import model_download_transport as transport
    transport.validate_options(timeout_seconds,cancel)
    if type(port) is not int or port not in (11434,11435):raise ValueError('invalid owned model service port')
    deadline=time.monotonic()+timeout_seconds
    content={k:v for k,v in plan.items() if k!='planSha256'}
    if digest(canonical(content))!=plan.get('planSha256') or accepted_sha!=plan['planSha256']:
        raise ValueError('explicit plan acknowledgement required')
    # The owner must verify its live process, listener and child-only model path.
    # A loopback URL alone does not establish which daemon receives the request.
    if not callable(service_guard):raise ValueError('owned model service guard required; standalone pull is disabled')
    model=selected_model(plan.get('model'))
    if not reviewed_identity(model,plan.get('manifestSha256')):raise ValueError('unreviewed model manifest')
    service_guard(plan['destination'])
    transport.active(deadline,cancel)
    if inspect(plan['destination'],model=model,timeout_seconds=min(40,deadline-time.monotonic()),cancel=cancel)!=plan:
        raise ValueError('model tag/plan changed; inspect again')
    transport.active(deadline,cancel)
    return transport.pull_and_check(model,plan['manifestSha256'],plan['destination'],service_guard,
                                    timeout_seconds=deadline-time.monotonic(),cancel=cancel,port=port)

def main(argv=None):
    p=argparse.ArgumentParser(description=__doc__);sub=p.add_subparsers(dest='command',required=True)
    inspect_parser=sub.add_parser('inspect');inspect_parser.add_argument('--models-dir',required=True);inspect_parser.add_argument('--output',type=Path,required=True)
    inspect_parser.add_argument('--model',choices=MODELS,default=MODEL)
    pull=sub.add_parser('download');pull.add_argument('--plan',type=Path,required=True);pull.add_argument('--accept-plan-sha256',required=True);pull.add_argument('--result',type=Path,required=True)
    a=p.parse_args(argv)
    if a.command=='inspect':
        plan=inspect(a.models_dir,model=a.model)
        with a.output.open('x',encoding='utf-8') as f:json.dump(plan,f,indent=2)
        print(json.dumps(plan,indent=2));return 0
    if a.plan.stat().st_size>65536:raise ValueError('plan limit')
    plan=json.loads(a.plan.read_text());print(json.dumps(plan,indent=2),flush=True)
    result=download(plan,a.accept_plan_sha256)
    with a.result.open('x',encoding='utf-8') as f:json.dump(result,f,indent=2)
    print(json.dumps(result));return 0

if __name__=='__main__':raise SystemExit(main())
