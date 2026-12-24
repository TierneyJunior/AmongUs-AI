"""Optional cloud routes, seat style and read-only spectator tools."""
import http.client
import json
import re
import threading
from time import monotonic
from http_response_deadline import arm

ENDPOINTS = {
    'OpenAI': ('api.openai.com', '/v1/chat/completions'),
    'Claude': ('api.anthropic.com', '/v1/messages'),
    'Gemini': ('generativelanguage.googleapis.com', '/v1beta/openai/chat/completions'),
    'DeepSeek': ('api.deepseek.com', '/chat/completions'),
    'OpenRouter': ('openrouter.ai', '/api/v1/chat/completions'),
}
STYLES = {
    'Scout': 'Curious and bold. Seek new evidence, take calculated risks. Speak in short casual fragments.',
    'Analyst': 'Cautious. Test timelines and look for contradictions. Use precise, understated language.',
    'Diplomat': 'Warm and persuasive. Build alliances and ask useful follow-ups. Avoid needless risks.',
    'Maverick': 'Independent and daring. Challenge consensus with dry humor. Change course when evidence changes.',
    'Skeptic': 'Wary of easy stories. Probe weak alibis in blunt language. Prefer a safe exit.',
    'Wildcard': 'Playful and unpredictable. Use occasional slang. Weigh risky bluffs against your win condition.',
}
# Only an explicit selection in this launcher process can authorize a cloud call.
KEYS = {}
LIMIT = 0
LOCK = threading.Lock()
WATCH = False
SNAP = {}


def style(cfg, slot):
    value = cfg.get('styles', {})
    chosen = value.get(slot) if isinstance(value, dict) else None
    if isinstance(chosen, str) and chosen in STYLES:
        return chosen
    return tuple(STYLES)[(int(slot[-3:])-1) % len(STYLES)]


def valid(value, spec):
    if 'enum' in spec and value not in spec['enum']:
        return False
    kind = spec.get('type')
    types = {'string': (str,), 'number': (float, int), 'integer': (int,), 'boolean': (bool,),
             'object': (dict,), 'array': (list,), 'null': (type(None),)}
    if isinstance(kind, list):
        return any(valid(value, dict(spec, type=k)) for k in kind)
    if kind and type(value) not in types.get(kind, ()):
        return False
    if isinstance(value, dict):
        props = spec.get('properties', {})
        return (set(spec.get('required', props)) <= set(value) <= set(props)
                and all(valid(item, props[k]) for k, item in value.items()))
    if isinstance(value, list):
        return (spec.get('minItems', 0) <= len(value) <= spec.get('maxItems', 64)
                and all(valid(x, spec.get('items', {})) for x in value))
    if isinstance(value, str):
        return spec.get('minLength', 0) <= len(value) <= spec.get('maxLength', 4096)
    if type(value) in (int, float):
        return spec.get('minimum', -1e12) <= value <= spec.get('maximum', 1e12)
    return True


def cloud(provider, model, messages, schema, limit, temperature, check):
    global LIMIT
    host, path = ENDPOINTS[provider]
    if check() < .35:
        raise ValueError('Short deadline')
    with LOCK:
        key = KEYS.get((provider, model))
        if not key or LIMIT <= 0:
            raise ValueError('Cloud disabled')
        LIMIT -= 1
    headers = {'Content-Type': 'application/json'}
    rules = 'Return only one JSON object matching this schema. No markdown. ' + json.dumps(schema)
    system = '\n'.join(m['content'] for m in messages if m['role']=='system') + '\n' + rules
    turns = [m for m in messages if m['role'] in ('user', 'assistant')]
    body = dict(model=model, messages=turns, max_tokens=min(1024, limit+128))
    if provider == 'Claude':
        headers.update({'x-api-key': key, 'anthropic-version': '2023-06-01'})
        body['system'] = system
    else:
        headers['Authorization'] = 'Bearer ' + key
        body['messages'] = [dict(role='system', content=system), *turns]
        body['response_format'] = {'type':'json_object'}
        if provider == 'OpenAI':
            body['max_completion_tokens'] = body.pop('max_tokens')
        else:
            body['temperature'] = temperature
    raw = json.dumps(body).encode()
    if len(raw)>65536:
        raise ValueError('Prompt too large')
    conn = http.client.HTTPSConnection(host, timeout=min(5, check()))
    timer = None
    try:
        conn.connect()
        timer = arm(conn, monotonic()+check())
        conn.request('POST', path, raw, headers)
        res = conn.getresponse()
        if res.status != 200:
            raise ValueError('Cloud unavailable')
        data = res.read(65537)
        if len(data)>65536:
            raise ValueError('Cloud response too large')
        payload = json.loads(data)
        answer = (next((b['text'] for b in payload['content'] if b['type']=='text'), '')
                  if provider=='Claude' else payload['choices'][0]['message']['content'])
        obj = json.loads(answer)
        if not isinstance(obj,dict) or not valid(obj,schema):
            raise ValueError('Invalid cloud reply')
        check()
        return obj
    finally:
        if timer:
            timer.cancel()
        conn.close()


def connect(parent, choices, refresh):
    import tkinter as tk
    from tkinter import ttk, messagebox
    win = tk.Toplevel(parent)
    win.title('Cloud models • optional')
    win.transient(parent)
    win.grab_set()
    win.protocol("WM_DELETE_WINDOW", lambda: (win.destroy(),parent.grab_set()))
    form = ttk.Frame(win,padding=18)
    form.pack()
    ttk.Label(form,text='This launch only',font=('Segoe UI',15,'bold')).grid(columnspan=2,sticky='w')
    ttk.Label(form,text='Selected seats send their own observations, goals and game chat to the provider.\n'
              'Get everyone’s consent first. API charges may apply. Keys stay in this process.\n'
              'Use a model that supports JSON replies. Keep local Qwen available for fallback.').grid(columnspan=2,pady=10)
    provider = ttk.Combobox(form,values=tuple(ENDPOINTS),state='readonly')
    provider.current(0)
    model = ttk.Entry(form,width=38)
    key = ttk.Entry(form,show='*')
    cap = ttk.Spinbox(form,from_=1,to=500)
    cap.set(str(LIMIT or 20))
    for row,(label,widget) in enumerate([('Provider',provider),('Exact model ID',model),('API key',key),
                                         ('Calls left across providers',cap)],2):
        ttk.Label(form,text=label).grid(row=row,column=0,sticky='w')
        widget.grid(row=row,column=1,sticky='ew',pady=4)
    agree = tk.BooleanVar(win)
    ttk.Checkbutton(form,text='Everyone agrees to cloud processing and I accept possible costs.',
                    variable=agree).grid(row=6,columnspan=2,pady=8)
    def add():
        global LIMIT
        name = model.get().strip()
        secret = key.get().strip()
        if not (agree.get() and re.fullmatch(r'[\w./:-]{1,100}',name,re.ASCII) and
                re.fullmatch(r'[!-~]{8,512}',secret) and re.fullmatch('[0-9]{1,3}',cap.get())
                and 1<=int(cap.get())<=500):
            messagebox.showerror('Cloud','Check the model, key, call limit and consent.',parent=win)
            return
        KEYS[provider.get(),name] = secret
        LIMIT = int(cap.get())
        choice = provider.get()+' | '+name
        if choice not in choices:
            choices.append(choice)
        key.delete(0,'end')
        refresh()
        win.destroy()
        parent.grab_set()
    ttk.Button(form,text='Add to seat choices',command=add).grid(row=7,columnspan=2)


def snapshot(slot, f, player, cfg, route):
    if not WATCH:
        return
    book = getattr(player,'book',None)
    debate = getattr(player,'debate',None)
    names = getattr(debate,'names',{}) or {}
    def scores(field):
        values = getattr(book, field, {}) or {}
        return ', '.join(f'{names.get(k) or "ID "+str(k)} {v:.1f}'
                         for k,v in sorted(values.items(),key=lambda item:-item[1])[:4] if v>0) or 'No positive signals'
    memory = getattr(book,'memory',None)
    rooms = [str(item[1]) for item in list(getattr(book,'rooms',()))[-5:]]
    events = [str(item[-1]) for item in list(getattr(memory,'events',()))[-3:]]
    SNAP[slot] = (monotonic(), f['round'], f['phase'], style(cfg,slot), route,
                  getattr(player,'private_goal','') or 'Observing',
                  getattr(debate,'current_plan','') or 'No plan recorded',
                  scores('suspicions'), scores('trust'), ' → '.join(rooms), ' • '.join(events))


def spectate(op, run):
    """Tk stays on the main thread. No spectator data flows back into a seat."""
    import tkinter as tk
    from tkinter import ttk
    out = []
    def control():
        try:
            out.append(run(op))
        except Exception:
            op.submit('stop')
            out.append(1)
    root = tk.Tk()
    root.title('EHR AI • Spectator debug')
    root.configure(bg='#0c1624',padx=22,pady=18)
    def label(text, size=11, color='#eff8ff'):
        w=tk.Label(root,text=text,font=('Segoe UI',size),fg=color,bg='#0c1624',
                   anchor='w',justify='left',wraplength=480)
        w.pack(anchor='w',fill='x',pady=3)
        return w
    label('SPECTATOR   /   DEBUG',16,'#74e6ce')
    label('Private guest perspectives • Observers only',10)
    menu = ttk.Combobox(root,values=[f'guest-{i:03}' for i in range(1,15)],state='readonly')
    menu.pack(fill='x',pady=10)
    menu.current(0)
    status = label('Waiting for a guest…',11,'#7ac8ff')
    panels=[]
    for title in ['GOAL','MEETING PLAN','SUSPICION','TRUST','RECENT PLACES','MEMORY']:
        label(title,9,'#74e6ce')
        panels.append(label('—'))
    root.geometry('530x650')
    worker=threading.Thread(target=control,name='host-controls')
    worker.start()
    def paint():
        if not worker.is_alive():
            root.destroy()
            return
        row = SNAP.get(menu.get())
        active = row and monotonic()-row[0]<3
        status.config(text=(f'Round {row[1]} • {row[2]} • {row[3]} • {row[4]}'
                            if active else 'Waiting for a fresh observation…'))
        for w,value in zip(panels,row[5:] if active else ['']*6):
            w.config(text=str(value)[:112] if value else '—')
        root.after(350,paint)
    paint()
    if worker.is_alive():
        root.mainloop()
    worker.join()
    SNAP.clear()
    return out[0] if out else 1
