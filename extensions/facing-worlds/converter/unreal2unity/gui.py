"""Desktop front end for the converter — a small Tkinter window.

Deliberately stdlib only: Tkinter ships with Python, so the PyInstaller bundle
stays simple and there is no native extension to go missing inside the ``.app``.
That rules out true drag-and-drop (which needs ``tkinterdnd2``), so maps are
added with a file picker, from the command line, or by opening a map *with*
the app — macOS delivers those through the ``::tk::mac::OpenDocument`` event,
which is wired up below.

Run with ``python -m unreal2unity.gui`` or, once bundled, by opening the app.
"""

from __future__ import annotations

import os
import queue
from pathlib import Path
from collections import Counter
import math
import subprocess
import sys
import threading
import traceback

try:
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk
except ImportError as exc:                                   # pragma: no cover
    raise SystemExit(
        "unreal2unity's GUI needs Tkinter, which is missing from this Python.\n"
        "On macOS, install Python from python.org or `brew install python-tk`."
    ) from exc

from . import __version__, convert, convert_file, game, map_key
from .t3d import MapFormatError

MAP_FILETYPES = [
    ("Unreal maps", "*.unr *.unl *.t3d"),
    ("Unreal packages", "*.unr *.unl"),
    ("Unreal text exports", "*.t3d"),
    ("All files", "*.*"),
]


class ConverterApp:
    def __init__(self, root: tk.Tk):
        self.root = root
        self.map_path: str | None = None
        self.out_dir: str | None = None
        self.last_output: str | None = None
        self.messages: queue.Queue = queue.Queue()
        self.running = False

        self.game_dir = None
        self.cancel_event = threading.Event()
        self.closing = False
        self.base_output = str(Path.home() / "UT99 Exports")
        root.title(f"Unreal → Unity   |   UT99 extractor   {__version__}")
        root.minsize(740, 590)
        root.protocol("WM_DELETE_WINDOW", self.close)
        self._build()
        root.after(100, self._drain)

    # ---- layout ---------------------------------------------------------
    def _build(self) -> None:
        pad = {"padx": 12, "pady": 6}
        frame = ttk.Frame(self.root)
        frame.pack(fill="both", expand=True)
        frame.columnconfigure(1, weight=1)

        row = 0
        self.game_button = ttk.Button(frame,text="Choose UT folder…",command=self.choose_game)
        self.game_button.grid(row=row,column=0,sticky="we",**pad)
        self.game_label = ttk.Label(frame, text="Select the folder containing Maps, System and Textures", width=55)
        self.game_label.grid(row=row,column=1,columnspan=2,sticky="we",**pad)
        row += 1
        self.summary = ttk.Label(frame,text="Choose the game folder once to extract assets across every level.",foreground="#505f72")
        self.summary.grid(row=row,column=0,columnspan=3,sticky="we",padx=12,pady=(0,5))
        row += 1
        choices = ttk.LabelFrame(frame,text="Extract from game folder")
        choices.grid(row=row,column=0,columnspan=3,sticky="we",padx=12,pady=4)
        self.categories = {}
        self.choice_buttons = {}
        for i,(key,label) in enumerate(game.CATEGORIES.items()):
            choices.columnconfigure(i % 5,weight=1)
            self.categories[key] = tk.BooleanVar(value=True)
            box = ttk.Checkbutton(choices,text=label,variable=self.categories[key],
                                  command=lambda key=key:self.update_choices(key))
            box.grid(row=i//5,column=i%5,sticky="w",padx=8,pady=5)
            self.choice_buttons[key] = box
        self.all_button = ttk.Button(choices,text="Select all",command=lambda:self.set_choices(True))
        self.all_button.grid(row=2,column=0,sticky="w",padx=8,pady=5)
        self.none_button = ttk.Button(choices,text="Clear all",command=lambda:self.set_choices(False))
        self.none_button.grid(row=2,column=1,sticky="w",padx=8,pady=5)
        ttk.Label(choices,text="All Pickups includes weapons, ammo, health and power-ups.",
                  foreground="#505f72").grid(row=2,column=2,columnspan=3,sticky="w",padx=8)
        row += 1
        ttk.Label(frame, text="Single map", width=10).grid(row=row, column=0, sticky="w", **pad)
        self.map_label = ttk.Label(frame, text="Optional  •  use Convert map for one level", width=40, foreground="#666")
        self.map_label.grid(row=row, column=1, sticky="we", **pad)
        ttk.Button(frame, text="Add map…", command=self.choose_map).grid(
            row=row, column=2, sticky="e", **pad)

        row += 1
        ttk.Label(frame, text="Output", width=10).grid(row=row, column=0, sticky="w", **pad)
        self.out_label = ttk.Label(frame, text=self.base_output, width=40, foreground="#555")
        self.out_label.grid(row=row, column=1, sticky="we", **pad)
        ttk.Button(frame, text="Choose…", command=self.choose_out).grid(
            row=row, column=2, sticky="e", **pad)

        row += 1
        options = ttk.LabelFrame(frame, text="Map conversion settings")
        options.grid(row=row, column=0, columnspan=3, sticky="we", padx=12, pady=8)
        options.columnconfigure(3, weight=1)

        ttk.Label(options, text="Scale (Unreal units per metre)").grid(
            row=0, column=0, sticky="w", padx=8, pady=6)
        self.scale_var = tk.StringVar(value=str(convert.DEFAULT_UU_PER_METRE))
        ttk.Entry(options, textvariable=self.scale_var, width=8).grid(
            row=0, column=1, sticky="w", pady=6)
        ttk.Label(options, text="lower = bigger level", foreground="#777").grid(
            row=0, column=2, sticky="w", padx=8)

        self.textures_var = tk.BooleanVar(value=True)
        ttk.Checkbutton(options, text="Include map textures and materials",
                        variable=self.textures_var).grid(
            row=1, column=0, columnspan=2, sticky="w", padx=8, pady=2)

        self.package_var = tk.BooleanVar(value=True)
        ttk.Checkbutton(options, text="Write a .unitypackage per map",
                        variable=self.package_var).grid(
            row=2, column=0, columnspan=2, sticky="w", padx=8, pady=2)

        self.vrchat_var = tk.BooleanVar(value=False)
        ttk.Checkbutton(options, text="VRChat Conversion", variable=self.vrchat_var).grid(
            row=1, column=2, columnspan=2, sticky="w", padx=8, pady=2)
        self.common_var = tk.BooleanVar(value=True)
        ttk.Checkbutton(options, text="Share assets in Common (batch)", variable=self.common_var).grid(row=2, column=2, columnspan=2, sticky="w", padx=8)
        ttk.Label(options, text="Extra textures folder").grid(
            row=3, column=0, sticky="w", padx=8, pady=6)
        self.texdir_var = tk.StringVar(value="")
        ttk.Entry(options, textvariable=self.texdir_var).grid(
            row=3, column=1, columnspan=2, sticky="we", pady=6)
        ttk.Button(options, text="…", width=3, command=self.choose_texdir).grid(
            row=3, column=3, sticky="w", padx=(4, 8))

        row += 1
        buttons = ttk.Frame(frame)
        buttons.grid(row=row, column=0, columnspan=3, sticky="we", padx=12)
        self.extract_button = ttk.Button(buttons,text="Extract All",command=self.start_batch,state="disabled")
        self.extract_button.pack(side="left",padx=(0,8))
        self.convert_button = ttk.Button(buttons, text="Convert map",
                                         command=self.start, state="disabled")
        self.convert_button.pack(side="left")
        self.reveal_button = ttk.Button(buttons, text="Show output",
                                        command=self.reveal, state="disabled")
        self.reveal_button.pack(side="left", padx=8)
        self.cancel_button = ttk.Button(buttons,text="Cancel",command=self.cancel,state="disabled")
        self.cancel_button.pack(side="left")
        self.progress = ttk.Progressbar(buttons, mode="indeterminate", length=150)
        self.progress.pack(side="right")

        row += 1
        frame.rowconfigure(row, weight=1)
        log_frame = ttk.Frame(frame)
        log_frame.grid(row=row, column=0, columnspan=3, sticky="nsew", padx=12, pady=10)
        log_frame.rowconfigure(0, weight=1)
        log_frame.columnconfigure(0, weight=1)
        self.log = tk.Text(log_frame, height=8, width=74, wrap="word", state="disabled",
                           font="TkFixedFont")
        self.log.grid(row=0, column=0, sticky="nsew")
        bar = ttk.Scrollbar(log_frame, command=self.log.yview)
        bar.grid(row=0, column=1, sticky="ns")
        self.log.configure(yscrollcommand=bar.set)

        self.input_controls = [w for panel in (frame,options) for w in panel.winfo_children()
                               if isinstance(w,(ttk.Button,ttk.Checkbutton,ttk.Entry))]
        self._say(f"unreal2unity {__version__}")
        self._say("Choose UT folder → select categories → Extract. Folder runs use a new output folder.")
        self._say("Map textures use the setting above. Models include available skins.")
        self._say("Convert map ignores category filters and uses all available map assets.")

    # ---- helpers --------------------------------------------------------
    def _say(self, text: str) -> None:
        self.log.configure(state="normal")
        self.log.insert("end", text + "\n")
        self.log.see("end")
        self.log.configure(state="disabled")

    def _drain(self) -> None:
        """Pump messages from the worker thread onto the Tk main loop."""
        try:
            while True:
                kind, payload = self.messages.get_nowait()
                if kind == "log":
                    self._say(payload)
                elif kind == "progress":
                    done,total,detail = payload
                    self.progress.configure(maximum=total,value=done)
                    self._say(f"[{done}/{total}] {detail}")
                elif kind == "batch":
                    self.finish_batch(payload)
                elif kind == "done":
                    self._finish(payload)
        except queue.Empty:
            pass
        self.root.after(100, self._drain)

    def set_map(self, path: str) -> None:
        if not path or self.running:
            return
        self.map_path = path
        self.map_label.configure(text=os.path.basename(path), foreground="")
        self.convert_button.configure(state="normal")
        self._say(f"Map: {path}")

    # ---- actions --------------------------------------------------------
    def choose_game(self):
        if self.running:
            return
        folder = filedialog.askdirectory(title="Select Unreal Tournament, the parent of Maps and System")
        if folder:
            self.set_game(folder)

    def set_game(self, folder):
        try:
            paths = game.scan(folder)
        except (ValueError, OSError) as exc:
            messagebox.showerror("UT99 folder", str(exc))
            return
        self.game_dir = str(Path(folder).resolve())
        self.map_path = None
        self.convert_button.configure(state="disabled")
        self.map_label.configure(text="Optional  •  use Convert map for one level", foreground="#666")
        self.game_label.configure(text=self.game_dir)
        counts = Counter(p.suffix.lower() for p in paths)
        self.summary.configure(text="     ".join(f"{name}  {counts[ext]}" for ext,name in game.TYPES.items()))
        self._say(f"Found {len(paths)} packages under {self.game_dir}")
        self.update_choices()

    def update_choices(self, changed=None):
        if changed=="pickups" and self.categories["pickups"].get():
            self.categories["weapons"].set(True)
        if changed=="weapons" and not self.categories["weapons"].get():
            self.categories["pickups"].set(False)
        n = sum(v.get() for v in self.categories.values())
        self.extract_button.configure(text="Extract All" if n==len(self.categories) else "Extract Selected",
            state="normal" if self.game_dir and n and not self.running else "disabled")

    def set_choices(self,value):
        for var in self.categories.values():
            var.set(value)
        self.update_choices()

    def set_busy(self,busy,batch=False):
        self.running = busy
        for w in [self.game_button,self.all_button,self.none_button,*self.choice_buttons.values(),
                  *self.input_controls]:
            w.configure(state="disabled" if busy else "normal")
        self.cancel_button.configure(state="normal" if busy and batch else "disabled")
        self.convert_button.configure(state="normal" if self.map_path and not busy else "disabled")
        self.reveal_button.configure(state="normal" if self.last_output and not busy else "disabled")
        self.update_choices()

    def start_batch(self):
        if self.running or not self.game_dir:
            return
        options = {k for k,v in self.categories.items() if v.get()}
        if not options:
            return
        try:
            scale = float(self.scale_var.get())
            if not math.isfinite(scale) or scale<=0:
                raise ValueError
        except ValueError:
            messagebox.showerror("UT99 extraction","Scale must be a positive number.")
            return
        self.cancel_event.clear()
        self.set_busy(True,True)
        self.progress.configure(mode="determinate",maximum=1,value=0)
        self._say("Extracting " + ", ".join(game.CATEGORIES[k] for k in game.CATEGORIES if k in options))
        args=(self.game_dir,self.out_dir or self.base_output,options,scale,
              self.package_var.get(),self.textures_var.get())
        vrchat = self.vrchat_var.get() and "maps" in options
        if vrchat:
            self._say("VRChat Conversion enabled for maps.")
        threading.Thread(target=self.batch_work,args=args,kwargs={"vrchat":vrchat,"common":self.common_var.get()},daemon=True).start()

    def batch_work(self,*args,vrchat=False,common=True):
        try:
            directory,report = game.extract(*args,common=common,cancel=self.cancel_event,vrchat_conversion=vrchat,
                progress=lambda *info:self.messages.put(("progress",info)))
            self.messages.put(("batch",(directory,report,None)))
        except Exception:
            self.messages.put(("batch",(None,None,traceback.format_exc())))

    def finish_batch(self,payload):
        directory,report,error = payload
        if directory:
            self.last_output = directory
        self.set_busy(False)
        if error:
            self._say(error)
            messagebox.showerror("UT99 extraction",error.strip().splitlines()[-1])
        else:
            self._say(report["status"] + "   " + "   ".join(f"{k} {v}" for k,v in report["counts"].items()))
            self._say("   ".join(f"{k} {v}" for k,v in report["results"].items()))
            if report.get("common"):
                self._say(f"Common: {report['common']['unique_assets']} unique assets, {report['common']['reused']} repeated copies avoided.")
                if report["status"]=="Finished" and report["common"]["map_count"]>0:
                    self._say("Check report.json, then copy both entries inside Copy-to-Assets to your Unity Assets folder. See INSTALL.txt.")
                else:
                    self._say("Incomplete batch. Keep your working Unity files in place and check report.json.")
            if report.get("warning"):
                self._say(report["warning"])
            self._say("Report   " + os.path.join(directory,"report.json"))
            if not report["counts"]:
                self._say("No matching assets were written. Check the selected categories and report.")
        if self.closing:
            self.root.after_idle(self.root.destroy)

    def cancel(self):
        self.cancel_event.set()
        self.cancel_button.configure(state="disabled")
        self._say("Stopping after the current file. Completed files will be kept.")

    def close(self):
        if not self.running:
            self.root.destroy()
            return
        self.closing = True
        self.cancel()

    def choose_map(self) -> None:
        path = filedialog.askopenfilename(title="Choose an Unreal map",
                                          initialdir=os.path.join(self.game_dir,"Maps") if self.game_dir else "",
                                          filetypes=MAP_FILETYPES)
        self.set_map(path)

    def choose_out(self) -> None:
        path = filedialog.askdirectory(title="Choose an output folder")
        if path:
            self.out_dir = path
            self.out_label.configure(text=path, foreground="")

    def choose_texdir(self) -> None:
        path = filedialog.askdirectory(title="Folder containing .utx texture packages")
        if path:
            self.texdir_var.set(path)

    def reveal(self) -> None:
        if not self.last_output:
            return
        if sys.platform == "darwin":
            subprocess.run(["open", self.last_output], check=False)
        elif os.name == "nt":                                # pragma: no cover
            os.startfile(self.last_output)                   # noqa: S606
        else:                                                # pragma: no cover
            subprocess.run(["xdg-open", self.last_output], check=False)

    def start(self) -> None:
        if self.running or not self.map_path:
            return
        try:
            scale = float(self.scale_var.get())
            if scale <= 0 or not math.isfinite(scale):
                raise ValueError
        except ValueError:
            messagebox.showerror("Unreal → Unity",
                                 "Scale must be a positive number, e.g. 43.33.")
            return

        out_dir = self.out_dir or os.path.join(
            self.base_output,
            os.path.splitext(os.path.basename(self.map_path))[0] + "_unity")

        vrchat = self.vrchat_var.get()
        if vrchat:
            out_dir = os.path.join(self.out_dir or self.base_output,
                                   map_key(Path(self.map_path).stem) + "_VRChat")
            self._say("VRChat Conversion enabled. Import into a Worlds SDK project.")
        self.set_busy(True)
        self.progress.configure(mode="indeterminate",maximum=100,value=0)
        self.progress.start(12)
        self._say("")
        self._say(f"Converting → {out_dir}")

        texture_dirs = [self.texdir_var.get()] if self.texdir_var.get() else []
        if self.game_dir:
            texture_dirs.append(self.game_dir)
        thread = threading.Thread(
            target=self._work,
            args=(self.map_path, out_dir, scale, self.textures_var.get(),
                  texture_dirs, self.package_var.get(), vrchat),
            daemon=True)
        thread.start()

    def _work(self, map_path, out_dir, scale, with_textures, texture_dirs, package, vrchat=False):
        try:
            scene = convert_file(map_path, out_dir, uu_per_metre=scale,
                                 with_textures=with_textures,
                                 texture_dirs=texture_dirs,
                                 unity_package=package, vrchat_conversion=vrchat)
            self.messages.put(("done", (out_dir, scene, None)))
        except MapFormatError as exc:
            self.messages.put(("done", (out_dir, None, str(exc))))
        except Exception:                                    # pragma: no cover
            self.messages.put(("done", (out_dir, None, traceback.format_exc())))

    def _finish(self, payload) -> None:
        out_dir, scene, error = payload
        self.progress.stop()
        self.set_busy(False)
        if self.closing:
            self.root.after_idle(self.root.destroy)

        if error is not None:
            self._say("")
            self._say("Conversion failed:")
            for line in error.strip().splitlines():
                self._say("  " + line)
            messagebox.showerror("Unreal → Unity", error.strip().splitlines()[-1])
            return

        if scene.get("vrchat_conversion"):
            info = scene["meta"]["vrchat"]
            self._say(f"VRChat spawn candidates  {info['spawn_candidates']}    Manual review  {info['manual_starts']}")
            self._say(f"VRChat pickup models  {info['pickup_candidates']}    Local teleporter routes  {info['local_routes']}")
            if info.get("bgm"):
                self._say("Background music  " + (info["bgm"]["file"] or "missing " + info["bgm"]["song"]))
            if scene.get("unity_package"):
                self._say("Unity scene file  " + info["unity_folder"] + "/scene.json")
        counts = scene["meta"]["counts"]
        title = scene["meta"].get("title") or "(untitled)"
        self._say(f"Converted {title!r}")
        self._say("Geometry method  " + scene["meta"]["geometry_source"])
        for warning in scene["meta"]["warnings"]:
            self._say("Warning  " + warning)
        for label, key in (("world triangles","world_triangles"),("pickup models","pickup_models"),
                           ("effects","effects"),("grounded starts","grounded_starts"),("brushes", "brushes"), ("lights", "lights"),
                           ("player starts", "player_starts"),
                           ("teleporters", "teleporters"), ("pickups", "pickups"),
                           ("sky brushes", "sky_brushes"), ("textures", "textures")):
            if counts.get(key):
                self._say(f"    {label:<15}{counts[key]}")

        missing = scene["meta"].get("textures_missing") or {}
        if missing:
            total = sum(len(v) for v in missing.values())
            self._say(f"    {total} texture(s) not found: "
                      + ", ".join(f"{k} ({len(v)})" for k, v in list(missing.items())[:4]))

        package = scene.get("unity_package")
        if package:
            self._say("")
            self._say(f"Unity package: {package}")
            self._say("  In Unity: double-click it, Import, then")
            self._say("  Tools → Unreal2Unity → Import scene.json…")
        self.last_output = out_dir
        self.reveal_button.configure(state="normal")


def main(argv=None) -> int:
    argv = list(sys.argv[1:] if argv is None else argv)
    root = tk.Tk()
    app = ConverterApp(root)

    # macOS: opening a map with the app, or dropping one on its Dock icon.
    def _open_document(*paths):                              # pragma: no cover
        for path in paths:
            app.set_map(path)
            break
    try:                                                     # pragma: no cover
        root.createcommand("::tk::mac::OpenDocument", _open_document)
    except tk.TclError:
        pass

    for arg in argv:
        if os.path.isdir(arg):
            app.set_game(arg)
            break
        if os.path.isfile(arg):
            app.set_map(arg)
            break

    root.mainloop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
