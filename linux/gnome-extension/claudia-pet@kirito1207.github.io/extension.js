// claudia-pet 的 GNOME Shell 擴充功能：只負責「看」Claude 桌面端的視窗，把看到的告訴桌寵。
//
// Wayland 下普通程式讀不到別的視窗的位置，桌寵（XWayland 裡的一個視窗）自己找不到 Claude；GNOME Shell 是視窗管理器，看得到。
// 這裡盯著 Claude 的主視窗：位置、大小、最小化、在不在當前工作區，以及疊在它上面的那些視窗的範圍，
// 一有變化就在工作階段總線上廣播 io.github.kirito1207.ClaudiaPet.StateChanged(JSON)。桌寵收到後自己挪、自己藏。
// 不改 Claude、不動任何視窗、不攔輸入。
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Meta from 'gi://Meta';
import Shell from 'gi://Shell';

import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

const BUS_NAME = 'io.github.kirito1207.ClaudiaPet';
const OBJECT_PATH = '/io/github/kirito1207/ClaudiaPet';
const PROTOCOL = 1;
const IFACE_XML = `<node>
  <interface name="io.github.kirito1207.ClaudiaPet">
    <method name="GetState"><arg type="s" direction="out" name="state"/></method>
    <signal name="StateChanged"><arg type="s" name="state"/></signal>
    <property name="Protocol" type="u" access="read"/>
  </interface>
</node>`;

// Claude 桌面端：.desktop 叫 com.anthropic.Claude.desktop，視窗類名 com.anthropic.Claude
const CLAUDE_APP_IDS = ['com.anthropic.Claude.desktop', 'claude-desktop.desktop'];
const CLAUDE_CLASSES = ['com.anthropic.Claude', 'claude-desktop', 'Claude'];
const CLAUDE_EXES = ['claude-desktop'];   // 程序的執行檔名：類名對不上時的兜底
const PET_CLASS = 'claudia-pet';
// 會把 Claude 蓋住的視窗型別（選單、提示、通知這些一閃而過的不算）
const COVER_TYPES = new Set([
    Meta.WindowType.NORMAL, Meta.WindowType.DIALOG, Meta.WindowType.MODAL_DIALOG,
    Meta.WindowType.UTILITY, Meta.WindowType.TOOLBAR, Meta.WindowType.SPLASHSCREEN,
]);

function rectOf(r) {
    return [r.x, r.y, r.width, r.height];
}

export default class ClaudiaPetExtension extends Extension {
    enable() {
        this._handlers = [];           // [物件, 訊號 id]：關掉擴充功能時一個個斷開
        this._windowHandlers = new Map();   // MetaWindow → [訊號 id]
        this._last = '';
        this._pending = 0;

        this._tracker = Shell.WindowTracker.get_default();
        this._dbus = Gio.DBusExportedObject.wrapJSObject(IFACE_XML, this);
        this._dbus.export(Gio.DBus.session, OBJECT_PATH);
        this._nameId = Gio.bus_own_name(Gio.BusType.SESSION, BUS_NAME, Gio.BusNameOwnerFlags.NONE, null, null, null);

        const display = global.display;
        this._connect(display, 'window-created', (_d, w) => { this._watchWindow(w); this._queue(); });
        this._connect(display, 'restacked', () => this._queue());
        this._connect(display, 'notify::focus-window', () => this._queue());
        this._connect(display, 'in-fullscreen-changed', () => this._queue());
        this._connect(global.workspace_manager, 'active-workspace-changed', () => this._queue());
        for (const actor of global.get_window_actors())
            this._watchWindow(actor.meta_window);
        this._emit();
    }

    disable() {
        if (this._pending) {
            GLib.source_remove(this._pending);
            this._pending = 0;
        }
        for (const [w, ids] of this._windowHandlers)
            for (const id of ids) w.disconnect(id);
        this._windowHandlers.clear();
        for (const [obj, id] of this._handlers) obj.disconnect(id);
        this._handlers = [];
        if (this._nameId) {
            Gio.bus_unown_name(this._nameId);
            this._nameId = 0;
        }
        this._dbus?.unexport();
        this._dbus = null;
        this._exeCache = null;
        this._tracker = null;
    }

    // ---- D-Bus ----
    GetState() {
        return this._state();
    }

    get Protocol() {
        return PROTOCOL;
    }

    // ---- 盯視窗 ----
    _connect(obj, signal, fn) {
        this._handlers.push([obj, obj.connect(signal, fn)]);
    }

    _watchWindow(w) {
        if (!w || this._windowHandlers.has(w))
            return;
        // Claude 的位置在拖曳時每一幀都在變：馬上報，不等空閒（桌寵跟得越緊越好）。別的視窗攢一下再報
        const now = () => (this._isClaude(w) ? this._emit() : this._queue());
        const ids = [
            w.connect('position-changed', now),
            w.connect('size-changed', now),
            w.connect('notify::minimized', () => this._queue()),
            w.connect('workspace-changed', () => this._queue()),
            w.connect('notify::fullscreen', () => this._queue()),
            w.connect('unmanaged', () => {
                const list = this._windowHandlers.get(w);
                if (list) for (const id of list) w.disconnect(id);
                this._windowHandlers.delete(w);
                this._queue();
            }),
        ];
        this._windowHandlers.set(w, ids);
    }

    _isClaude(w) {
        if (!w || w.is_override_redirect() || w.get_window_type() !== Meta.WindowType.NORMAL)
            return false;
        const app = this._tracker?.get_window_app(w);
        if (app && CLAUDE_APP_IDS.includes(app.get_id()))
            return true;
        if (CLAUDE_CLASSES.includes(w.get_wm_class()) || CLAUDE_CLASSES.includes(w.get_gtk_application_id()))
            return true;
        return this._claudeExe(w.get_pid());
    }

    _claudeExe(pid) {
        if (!(pid > 0))
            return false;
        this._exeCache ??= new Map();
        if (!this._exeCache.has(pid)) {
            let exe = '';
            try {
                exe = GLib.file_read_link(`/proc/${pid}/exe`);
            } catch (_e) {}
            this._exeCache.set(pid, CLAUDE_EXES.includes(GLib.path_get_basename(exe)));
        }
        return this._exeCache.get(pid);
    }

    _isPet(w) {
        return w.get_wm_class() === PET_CLASS || w.get_wm_class_instance() === PET_CLASS;
    }

    // ---- 報告 ----
    _queue() {
        if (this._pending)
            return;
        this._pending = GLib.idle_add(GLib.PRIORITY_HIGH_IDLE, () => {
            this._pending = 0;
            this._emit();
            return GLib.SOURCE_REMOVE;
        });
    }

    _emit() {
        if (!this._dbus)
            return;
        const json = this._state();
        if (json === this._last)
            return;
        this._last = json;
        this._dbus.emit_signal('StateChanged', new GLib.Variant('(s)', [json]));
    }

    _state() {
        const ws = global.workspace_manager.get_active_workspace();
        // 當前工作區裡（包括所有工作區都顯示的）按層疊順序排好，最下面的在前
        const windows = global.display.sort_windows_by_stacking(
            global.get_window_actors().map(a => a.meta_window).filter(w => w && w.located_on_workspace(ws)));
        // Claude 主視窗：沒最小化的裡面挑最大的；都最小化了就報最大的那個（桌寵據此知道 Claude 還開著、只是收起來了）
        const claudes = windows.filter(w => this._isClaude(w));
        const all = global.get_window_actors().map(a => a.meta_window).filter(w => this._isClaude(w));
        const area = w => { const r = w.get_frame_rect(); return r.width * r.height; };
        const pick = list => list.reduce((a, b) => (area(b) > area(a) ? b : a), list[0]);
        const shown = claudes.filter(w => !w.minimized);
        const main = shown.length ? pick(shown) : all.length ? pick(all) : null;
        const state = {protocol: PROTOCOL, found: !!main};
        // 前景視窗全螢幕時報它的範圍（桌面模式「全螢幕時讓開」用；Wayland 原生視窗桌寵那邊用 X11 看不到）
        const fw = global.display.focus_window;
        state.focusFullscreen = fw && fw.is_fullscreen() && !fw.minimized && !this._isPet(fw) ? rectOf(fw.get_frame_rect()) : null;
        if (main) {
            const onWorkspace = main.located_on_workspace(ws);
            state.rect = rectOf(main.get_frame_rect());
            state.minimized = main.minimized;
            state.onWorkspace = onWorkspace;
            state.visible = onWorkspace && !main.minimized;
            state.fullscreen = main.is_fullscreen();
            state.focused = global.display.focus_window === main;
            state.scale = global.display.get_monitor_scale(main.get_monitor());
            // 疊在 Claude 上面的視窗（桌寵和一閃而過的選單、提示不算）：桌寵落在這些範圍裡就藏起來
            const covers = [];
            const i = windows.indexOf(main);
            if (i >= 0) {
                for (const w of windows.slice(i + 1)) {
                    if (w.minimized || w.is_override_redirect() || this._isPet(w) || !COVER_TYPES.has(w.get_window_type()))
                        continue;
                    if (!w.get_compositor_private()?.visible)
                        continue;
                    covers.push(rectOf(w.get_frame_rect()));
                }
            }
            state.covers = covers;
        }
        return JSON.stringify(state);
    }
}
