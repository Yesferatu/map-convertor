"""Pinned, isolated entry point for the Baseline 5 update."""
import hashlib
import json
import os
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time

ROOT=Path(__file__).resolve().parent


def check_files():
    files=json.loads((ROOT/'checksums.json').read_text(encoding='utf-8'))
    for name,expected in files.items():
        path=ROOT/name
        if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest()!=expected:
            raise RuntimeError('Incomplete or mixed Baseline 5.9.1 files. Extract the whole ZIP to a fresh folder. Check '+str(path))


def monitor(window,tk,ttk):
    from unreal2unity.progress import PREFIX,STAGES
    window.title('Facing Worlds   /   Installer 5.9.1')
    window.minsize(660,425)
    window.configure(bg='#101825')
    window.columnconfigure(0,weight=1)
    window.rowconfigure(1,weight=1)
    def label(parent,text,font,color,bg):
        return tk.Label(parent,text=text,font=('Segoe UI',*font),fg=color,bg=bg,anchor='w',justify='left')
    head=tk.Frame(window,bg='#101825',padx=26,pady=16)
    head.grid(row=0,column=0,sticky='ew')
    head.columnconfigure(0,weight=1)
    label(head,'Facing Worlds',(19,'bold'),'white','#101825').grid(row=0,column=0,sticky='w')
    timer=label(head,'00:00',(13,'bold'),'#83e9d3','#101825')
    timer.grid(row=0,column=1,sticky='e')
    label(head,'UNITY 2022    /    REFRESH ACTIVE WORLD    /    BASELINE 5.9.1',(9,'bold'),'#aabdd3','#101825').grid(row=1,column=0,sticky='w')
    panel=tk.Frame(window,bg='white',padx=26,pady=18)
    panel.grid(row=1,column=0,sticky='nsew')
    panel.columnconfigure(0,weight=1)
    title=label(panel,'Starting installer',(14,'bold'),'#102039','white')
    title.grid(row=0,column=0,sticky='w')
    counter=label(panel,'0 of 5 complete',(10,),'#445974','white')
    counter.grid(row=0,column=1,sticky='e')
    overall=ttk.Progressbar(panel,maximum=len(STAGES))
    overall.grid(row=1,column=0,columnspan=2,sticky='ew',pady=(8,15))
    detail=label(panel,'Checking package files',(10,),'#254163','white')
    detail.configure(wraplength=590,height=3)
    detail.grid(row=2,column=0,columnspan=2,sticky='ew')
    activity=ttk.Progressbar(panel,mode='indeterminate')
    activity.grid(row=3,column=0,columnspan=2,sticky='ew',pady=(4,14))
    activity.start(22)
    history=tk.Text(panel,height=6,width=75,font=('Consolas',9),relief='flat',padx=10,pady=8,
                    bg='#eef3f8',fg='#233953',wrap='word',state='disabled')
    history.grid(row=4,column=0,columnspan=2,sticky='nsew')
    panel.rowconfigure(4,weight=1)
    footer=tk.Frame(panel,bg='white')
    footer.grid(row=5,column=0,columnspan=2,sticky='ew',pady=(15,0))
    footer.columnconfigure(1,weight=1)
    log_dir=None
    log_file=None
    active=True
    last_error=''
    last_stage=0
    def open_logs():
        if log_dir: os.startfile(str(log_dir))
    def stop_waiting():
        if active and log_dir:
            try:
                (log_dir/'stop-waiting').touch()
                stop.configure(state='disabled')
                hint.configure(text='  Stopping the wait...')
            except OSError as exc:
                note(str(exc))
    def close():
        if active:
            window.iconify()
        else:
            window.destroy()
    logs=ttk.Button(footer,text='Open logs',command=open_logs,state='disabled')
    logs.grid(row=0,column=0)
    hint=label(footer,'  Leave Unity closed during setup.',(9,),'#425973','white')
    hint.grid(row=0,column=1,sticky='w')
    button=ttk.Button(footer,text='Minimize',command=close)
    button.grid(row=0,column=3)
    stop=ttk.Button(footer,text='Stop waiting',command=stop_waiting,state='disabled')
    stop.grid(row=0,column=2,padx=5)
    window.protocol('WM_DELETE_WINDOW',close)
    started=time.monotonic()
    messages=queue.Queue()
    command=[sys.executable,'-I','-B','-u','-X','utf8',str(ROOT/'start.py'),'--worker',*sys.argv[1:]]
    child=subprocess.Popen(command,env=dict(os.environ,FACE5_MONITOR='1',PYTHONIOENCODING='utf-8'),
                          stdout=subprocess.PIPE,stderr=subprocess.STDOUT,encoding='utf-8',errors='replace')
    def reader():
        for line in child.stdout:
            messages.put(line.rstrip())
        messages.put(child.wait())
    threading.Thread(target=reader,daemon=True).start()
    def note(text):
        print(text,flush=True)
        if log_file:
            try:
                log_file.write(text+'\n')
                log_file.flush()
            except OSError as exc:
                print('Progress log write failed:',exc,flush=True)
        history.configure(state='normal')
        history.insert('end',text+'\n')
        if int(history.index('end').split('.')[0])>120:
            history.delete('1.0','25.0')
        history.see('end')
        history.configure(state='disabled')
    def progress(event):
        nonlocal log_dir,log_file,last_stage
        if event.get('logs'):
            log_dir=Path(event['logs'])
            logs.configure(state='normal')
            try:
                log_file=(log_dir/'installer.log').open('w',encoding='utf-8')
            except OSError as e:
                note('Cannot open progress log: '+str(e))
        step=event['completed']
        last_stage=step
        overall.configure(value=step)
        counter.configure(text=f'{step} of {len(STAGES)} complete')
        title.configure(text=STAGES[step] if step<len(STAGES) else 'Scene saved')
        if event.get('waiting'):
            title.configure(text='Waiting for Unity')
            hint.configure(text='  Setup will resume automatically.')
            stop.configure(state='normal')
        else:
            hint.configure(text='  Leave Unity closed during setup.')
            stop.configure(state='disabled')
        status=event['detail']
        if event['total']:
            cur,total=event['current'],event['total']
            activity.stop()
            activity.configure(mode='determinate',maximum=total,value=cur)
            status=f'{cur:,} / {total:,}   {status}'
        elif step<len(STAGES):
            if str(activity['mode'])!='indeterminate':
                activity.configure(mode='indeterminate',maximum=100,value=0)
                activity.start(22)
        else:
            activity.stop()
            activity.configure(mode='determinate',maximum=1,value=1)
        if step==len(STAGES) and 'No Blueprint ID attached' in status:
            title.configure(text='Scene saved • Check world link',fg='#954717')
        detail.configure(text=status[:260])
        note(f'[{step}/{len(STAGES)} complete] '+status)
    def poll():
        nonlocal active,last_error
        elapsed=int(time.monotonic()-started)
        timer.configure(text=f'{elapsed//60:02d}:{elapsed%60:02d}')
        for _ in range(70):
            try:
                msg=messages.get_nowait()
            except queue.Empty:
                break
            if isinstance(msg,int):
                active=False
                stop.configure(state='disabled')
                button.configure(text='Close')
                if msg or last_stage!=len(STAGES):
                    activity.stop()
                    activity.configure(mode='determinate',value=0)
                    title.configure(text='Setup stopped',fg='#9e301d')
                    detail.configure(text=last_error[:260] or 'See the log below for details.')
                    hint.configure(text='  Open logs for diagnostic files.')
                else:
                    hint.configure(text='  Ready for desktop testing in Unity.')
                if log_file:
                    log_file.close()
                window.deiconify()
                return
            if msg.startswith(PREFIX):
                progress(json.loads(msg[len(PREFIX):]))
            elif msg:
                if not msg.startswith('Logs:'):
                    last_error=msg.strip()
                note(msg)
        window.after(100,poll)
    window.after(10,poll)
    window.mainloop()
    return child.wait()


def main():
    check_files()
    sys.path.insert(0,str(ROOT))
    from unreal2unity import auto_install
    if Path(auto_install.__file__).resolve().parent!=ROOT/'unreal2unity' or auto_install.BUILD!='FacingWorlds-Unity2022-5.9.1':
        raise RuntimeError('Wrong installer module loaded.')
    if hasattr(sys.stdout,'reconfigure'):
        sys.stdout.reconfigure(errors='replace')
    print('Baseline 5.9.1 |',ROOT,flush=True)
    if len(sys.argv)>1 and sys.argv[1] in ('--worker','--console'):
        del sys.argv[1]
        return auto_install.main()
    if '-h' in sys.argv or '--help' in sys.argv:
        return auto_install.main()
    try:
        import tkinter as tk
        from tkinter import ttk
        root=tk.Tk()
    except Exception as exc:
        print('Progress window unavailable. Using console progress:',exc)
        os.environ.pop('FACE5_MONITOR',None)
        return auto_install.main()
    return monitor(root,tk,ttk)


if __name__=='__main__':
    sys.exit(main())
