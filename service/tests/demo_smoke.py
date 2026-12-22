"""Run against a fresh loopback demo. No third-party dependencies."""
import json,urllib.request as req,urllib.error as err
def check(url,model=True):
    http=req.build_opener(req.ProxyHandler({}))
    cookies={}
    def api(path,method='GET',body=None,user='A',status=200):
        h={'Content-Type':'application/json'}
        if user in cookies:h['Cookie']=cookies[user]
        if isinstance(body,bytes):
            h['Content-Type']='multipart/form-data; boundary=cards-test'
            data=body
        else:
            data=json.dumps(body).encode() if body is not None else None
        request=req.Request(url+path,method=method,headers=h,data=data)
        try:resp=http.open(request,timeout=15)
        except err.HTTPError as error:resp=error
        with resp:
            assert resp.status==status,(method,path,status,resp.status,resp.read()[:160])
            if 'Set-Cookie' in resp.headers:
                s=resp.headers['Set-Cookie'].lower()
                assert all(k in s for k in ['httponly','secure','samesite=strict'])
                cookies[user]=resp.headers['Set-Cookie'].split(';')[0]
            if status==200:
                return json.load(resp) if resp.headers['Content-Type'].startswith('application/json') else resp.read()
    assert b'smpDemo = true' in api('/mode.js')
    for route in ['/','/demo.html','/brigade/','/markup/']:
        assert b'/mode.js' in api(route),route
    h=api('/api/health')
    assert h['cards']==10 and (h['ai']=='loaded')==model,h
    assert len(api('/api/samples'))==10
    assert api('/api/samples/01_control.json')['synthetic']
    assert len(api('/api/store/cards?withReport=true'))==10
    path='/api/store/cards/DEMO-02'
    c=api(path)['card']
    assert api(path,user='B')['report']['errors']==1
    assert cookies['A']!=cookies['B']
    api(path+'/send','POST',status=409)
    c['times']['arrival']='2026-03-02T10:15:00'
    assert api(path,'PUT',c)['report']['errors']==0
    assert api(path,user='B')['report']['errors']==1
    assert api(path+'/send','POST')['meta']['brigadeStatus']=='sent'
    api(path,'PUT',c,status=409)
    api(path+'/reset','POST')
    assert api(path)['report']['errors']==1
    markup='/api/markup/DEMO-01'
    api(markup,'PUT',{'skipped':True})
    assert api(markup)['labelState']=='skipped' and api(markup,user='B')['labelState']=='none'
    assert api('/api/dataset/stats')['skipped']==1
    for route in ['/api/admin/reload-model','/api/ai/analyze']:
        api(route,'POST',status=403)
    def upload(files,single=False,status=200):
        body=b''
        for name,value in files:
            body+=b'--cards-test\r\nContent-Disposition: form-data; name="file"; filename="'+name.encode()+b'"\r\nContent-Type: application/octet-stream\r\n\r\n'+value+b'\r\n'
        endpoint='/api/cards/validate-file' if single else '/api/store/upload'
        return api(endpoint,'POST',body+b'--cards-test--\r\n',status=status)
    payload=('sample.json',json.dumps(dict(c,id='DEMO-02',complaints='Example A')).encode())
    xml=('test.xml','<ROOT NUMV="15"><П20_ЖАЛОБЫ>Учебная запись</П20_ЖАЛОБЫ></ROOT>'.encode())
    assert upload([xml],True)['card']['complaints']=='Учебная запись'
    assert upload([payload],True)['card']['complaints']=='Example A'
    assert len(api('/api/store/cards'))==10
    uploaded=upload([payload,xml])
    assert all(r['status']=='added' for r in uploaded),uploaded
    uid,xid=[r['id'] for r in uploaded]
    assert uid.startswith('USER-')
    own='/api/store/cards/'+uid
    api(own,user='B',status=404)
    api(own+'/file',user='B',status=404)
    api(own,'DELETE',user='B',status=404)
    assert api(own)['card']['complaints']=='Example A'
    c['complaints']='Updated A'
    api(own,'PUT',c)
    assert api(own+'/file')['complaints']=='Updated A'
    assert api(own+'/file?original=true')['complaints']=='Example A'
    ownXml='/api/store/cards/'+xid
    xc=api(ownXml)['card']
    xc['complaints']='Edited XML'
    api(ownXml,'PUT',xc)
    assert b'Edited XML' in api(ownXml+'/file')
    api(ownXml+'/reset','POST')
    assert api(ownXml)['card']['complaints']=='Учебная запись'
    tags={'pain':True,'oncology':False,'vaccine':False,'seizures':False,'vomiting':False}
    api('/api/markup/'+uid,'PUT',{'labels':tags})
    export='/api/dataset/export'
    assert json.loads(api(export))['id']==uid
    assert not api(export,user='B')
    assert all(r['status']=='error' for r in upload([('bad.txt',b'{}'),('bad.xml',b'<ROOT/>'),('big.json',b'x'*65537)]))
    upload([payload]*4,status=400)
    assert all(r['status']=='added' for r in upload([payload]*3))
    assert upload([payload])[0]['status']=='error'
    api(own,'DELETE',status=204)
    assert not api(export)
    assert upload([payload])[0]['status']=='added'
    api(path,'DELETE',status=204)
    api(path,status=404)
    assert api(path,user='B')['report']['errors']==1
    api(markup,'PUT',{'skipped':True},user='B')
    api('/api/demo/reset','POST',status=204)
    assert api('/api/dataset/stats')['total']==10
    assert api('/api/dataset/stats')['skipped']==0
    assert api('/api/dataset/stats',user='B')['skipped']==1
    assert api(path)['report']['errors']==1
    api(ownXml,status=404)
    api(markup,'PUT',{'skipped':True})
    print('PASS: JSON, XML, downloads, JSONL, quotas, deletion, session reset',flush=True)
    for i in [6,7]:
        card=api('/api/store/cards/DEMO-0'+str(i))['card']
        rep=api('/api/cards/validate','POST',card)
        assert any(v['ruleId']=='R-01' for v in rep['violations'])==(model and i==6)
    api('/api/cards/validate','POST',{'complaints':'a'*600},status=400)
    api('/api/cards/validate','POST',{'complaints':'a'*17000},status=413)
    print('PASS: screens, cards, reports, isolation, send/reset, labels, forbidden operations, body limits',flush=True)
    return api

if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=18473)
    parser.add_argument("--no-model", action="store_true")
    args = parser.parse_args()
    check(f"http://127.0.0.1:{args.port}", not args.no_model)
