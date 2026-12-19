using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace VideoEditor;

/// Undo / redo. Each step carries a full snapshot of the project (parts, clip order and transitions, layers, subtitles and style,
/// look, audio, music, fades, rotation, framing, effect, tools, AI) and a label saying what was done.
///
/// Rules:
/// - Every path that changes something calls PushUndo("label") BEFORE the change, while the value is still old.
/// - A second, third PushUndo inside one user action (same dispatcher step) is ignored: the action becomes one step.
///   Operations containing await are wrapped with UndoStep("label") (using).
/// - With merge (slider, text box, layer…) the same label + same target within ~1 s (or while the mouse is down,
///   the box is focused) does not open a new step.
/// - A record does not enter the stack immediately: only when the state really changes (a no-op click does not clear the redo stack).
/// - Restoring does not reopen media: clips and layers come back as the same objects.
/// - Opening a project / new project clears the history; unrelated to "Save history" (ProjectHistory).
public partial class MainWindow
{
    sealed class UndoSnap
    {
        public string Label;                       // what comes back when this step is undone ("Layer moved (V3)")
        public string Json;                        // Capture(false) without media list and position: comparison + restore
        public List<ClipRef> Clips;                // clip objects (with cached info and thumbnails)
        public List<double> Offs, TDur;
        public List<string> TKind;
        public List<Seg> Segs;
        public List<OverlayLayer> LayerRefs;       // layer objects (player and selection are bound to them)
        public List<OverlayLayer> LayerCopies;     // their settings at that time (deep copy, keyframes included)
        public List<SubCue> Subs;
        public DateTime Born;
    }

    const int UndoMax = 150;
    static readonly System.Text.Json.JsonSerializerOptions UndoOpts = new(ProjectFile.Json) { WriteIndented = false };
    readonly List<UndoSnap> _undo = new(), _redo = new();
    UndoSnap _pend;                     // taken record that enters the stack once the state changes
    int _undoMute, _undoGroup;          // restore / project open; awaited group
    bool _undoBusy;                     // a record was already taken in this dispatcher step
    object _mergeKey;
    string _mergeLabel;
    DateTime _mergeAt;
    UndoSnap _mergeSnap;
    readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    void InitUndo()
    {
        _undoTimer.Tick += (s, e) =>
        {
            if (_pend == null) { _undoTimer.Stop(); return; }
            UpdateUndoButtons();
        };
        ToolTipService.SetShowOnDisabled(BtnUndo, true);
        ToolTipService.SetShowOnDisabled(BtnRedo, true);
        UpdateUndoButtons();
    }

    // ================================================================ record
    /// Call before the change. The returned record is for changing the label later (e.g. track number when a drag ends).
    UndoSnap PushUndo(string label, object merge = null)
    {
        if (_undoMute > 0 || !_loaded) return null;
        if (_undoGroup > 0 || _undoBusy) return null;   // part of the same action
        var now = DateTime.UtcNow;
        if (merge != null && _mergeSnap != null && label == _mergeLabel && Equals(merge, _mergeKey)
            && (_pend == _mergeSnap || (_undo.Count > 0 && _undo[^1] == _mergeSnap))
            && ((now - _mergeAt).TotalSeconds < 1.0 || MouseHeld || merge is UIElement { IsKeyboardFocusWithin: true }))
        {
            _mergeAt = now;
            return _mergeSnap;
        }
        SettleUndo(true);
        _pend = TakeSnap(label);
        _mergeKey = merge; _mergeLabel = label; _mergeAt = now; _mergeSnap = merge != null ? _pend : null;
        _undoBusy = true;
        Dispatcher.BeginInvoke(() => _undoBusy = false, DispatcherPriority.Normal);
        _undoTimer.Start();
        return _pend;
    }

    /// Makes an operation containing await one step: using (UndoStep("Video added")) { await …; }
    /// Snap: this group's record (null in a nested group); for changing the label later.
    UndoScope UndoStep(string label)
    {
        var snap = PushUndo(label);
        _undoGroup++;
        return new UndoScope(this, snap);
    }

    sealed class UndoScope : IDisposable
    {
        MainWindow _w;
        public readonly UndoSnap Snap;
        public UndoScope(MainWindow w, UndoSnap snap) { _w = w; Snap = snap; }
        public void Dispose()
        {
            if (_w == null) return;
            _w._undoGroup = Math.Max(0, _w._undoGroup - 1);
            _w.UpdateUndoButtons();
            _w = null;
        }
    }

    /// An action ended: the next PushUndo opens a new step (for programmatic consecutive actions and tests)
    void UndoActionDone() { _undoBusy = false; _mergeSnap = null; }

    /// Clears the undo history (on project open / new project)
    void ClearUndo()
    {
        _undo.Clear(); _redo.Clear();
        _pend = null; _mergeSnap = null; _undoBusy = false;
        UpdateUndoButtons();
    }

    UndoSnap TakeSnap(string label) => new()
    {
        Label = label,
        Json = UndoJson(),
        Clips = _clips.ToList(),
        Offs = _clips.Select(c => c.Off).ToList(),
        TKind = _clips.Select(c => c.TransKind).ToList(),
        TDur = _clips.Select(c => c.TransDur).ToList(),
        Segs = SegOps.Clone(_segs),
        LayerRefs = _layers.ToList(),
        LayerCopies = _layers.Select(l => KeyAnim.Has(l) ? KeyAnim.Stored(l) : l.Clone()).ToList(),
        Subs = _subs.Select(c => c.Clone()).ToList(),
        Born = DateTime.UtcNow,
    };

    string UndoJson()
    {
        var p = Capture(false);
        p.Media = null; p.Pos = 0;
        return JsonSerializer.Serialize(p, UndoOpts);
    }

    bool SameClipRefs(UndoSnap s) => s.Clips.Count == _clips.Count && s.Clips.Select((c, i) => c == _clips[i]).All(x => x);

    /// Commits the pending record: pushes it if the state changed (redo stack is cleared); otherwise drops it if final
    void SettleUndo(bool final)
    {
        if (_pend == null) return;
        string json;
        try { json = UndoJson(); } catch { return; }
        if (json != _pend.Json || !SameClipRefs(_pend))
        {
            _undo.Add(_pend);
            if (_undo.Count > UndoMax) _undo.RemoveAt(0);
            _redo.Clear();
            _pend = null;
        }
        else if (final || (_undoGroup == 0 && !MouseHeld && (DateTime.UtcNow - _pend.Born).TotalSeconds > 1.5))
        {
            if (_mergeSnap == _pend) _mergeSnap = null;
            _pend = null;
        }
    }

    // ================================================================ undo / redo
    void Undo() => UndoRedo(true, 1);
    void Redo() => UndoRedo(false, 1);

    /// Undo (undo=true) or redo n steps
    void UndoRedo(bool undo, int n)
    {
        if (_undoGroup > 0) { Toast(Loc.T("undo.busy")); return; }
        if (!_loaded) return;
        if (_fc != FcKind.None) EndFrameCrop(false);   // DD1: undo while crop mode is on: cancel the mode first
        SettleUndo(true);
        var from = undo ? _undo : _redo;
        var to = undo ? _redo : _undo;
        if (from.Count == 0) { UpdateUndoButtons(); Toast(undo ? Loc.T("undo.nothing_undo") : Loc.T("undo.nothing_redo")); return; }
        var cur = TakeSnap(null);
        UndoSnap target = null;
        var labels = new List<string>();
        for (int k = 0; k < n && from.Count > 0; k++)
        {
            var e = from[^1]; from.RemoveAt(from.Count - 1);
            var now = target ?? cur;
            if (e.Json == now.Json && e.Clips.SequenceEqual(now.Clips)) { k--; continue; }   // unchanged step: skip
            // to the opposite stack: the state before this step (after it when redoing), with the same label
            var back = target ?? cur;
            back.Label = e.Label;
            to.Add(back);
            target = e;
            labels.Add(e.Label);
        }
        if (target == null) { UpdateUndoButtons(); Toast(undo ? Loc.T("undo.nothing_undo") : Loc.T("undo.nothing_redo")); return; }
        ApplySnap(target, cur.Json);
        _mergeSnap = null; _undoBusy = false;
        UpdateUndoButtons();
        if (_insp == InspKind.Music) UpdateMusicValues();   // UX round 2: keep the trim / volume info on the music page fresh
        _frameSig = null; ApplyClipFrame();                   // if the clip view (Seg.View) or edge setting was undone
        string what = labels.Count == 1 ? labels[0] : Loc.F("undo.steps_range", labels.Count, labels[0], labels[^1]);
        Toast(Loc.F(undo ? "undo.undone" : "undo.redone", what));
    }

    /// Applies the snapshot to the project; leaves unchanged sections alone
    void ApplySnap(UndoSnap s, string curJson)
    {
        var cur = JsonSerializer.Deserialize<ProjectFile>(curJson, UndoOpts);
        var p = JsonSerializer.Deserialize<ProjectFile>(s.Json, UndoOpts);
        string J(object o) => JsonSerializer.Serialize(o, UndoOpts);
        _undoMute++;
        try
        {
            if (_playing) Pause();
            int selSub = _subList?.SelectedIndex ?? -1;

            // clips and transitions (same objects: thumbnails and info are not reread)
            bool clipsMoved = s.Clips.Count != _clips.Count || s.Clips.Where((c, i) => c != _clips[i] || Math.Abs(s.Offs[i] - c.Off) > 1e-9).Any();
            bool transChanged = J(cur.Trans) != J(p.Trans);
            _clips = s.Clips.ToList();
            for (int i = 0; i < _clips.Count; i++) { _clips[i].Off = s.Offs[i]; _clips[i].TransKind = s.TKind[i]; _clips[i].TransDur = s.TDur[i]; }

            // parts (selection stays if still valid)
            _segs = SegOps.Clone(s.Segs);
            if (_sel >= _segs.Count) _sel = -1;
            _selSegs.RemoveWhere(i => i >= _segs.Count);

            // look and audio
            _g.Bright = p.G.Bright; _g.Contrast = p.G.Contrast; _g.Sat = p.G.Sat; _g.Gamma = p.G.Gamma; _g.Speed = p.G.Speed; _g.Volume = p.G.Volume;
            _rot = p.Rot;
            ChkFlipH.IsChecked = p.FlipH; ChkFlipV.IsChecked = p.FlipV; ChkMute.IsChecked = p.Mute;
            PFadeIn.Value = p.FadeIn; PFadeOut.Value = p.FadeOut;

            // music
            if (!string.Equals(p.Mp3, _mp3Path, StringComparison.OrdinalIgnoreCase))
            {
                if (p.Mp3 == null) RemoveMp3(); else SetMp3(p.Mp3, true);
            }
            PMp3Vol.Value = p.Mp3Vol; PMp3Off.Value = p.Mp3Offset; ChkMp3Loop.IsChecked = p.Mp3Loop;
            _mp3In = p.Mp3In; _mp3Len = p.Mp3Len;   // music trim (IP8)
            _mp3FadeIn = p.Mp3FadeIn; _mp3FadeOut = p.Mp3FadeOut;   // UX round 2

            // effect
            string fx = p.FxKey ?? "none";
            if (fx != _fxKey || Math.Abs(p.FxK - _fxK) > 1e-9)
            {
                _fxKey = fx; _fxK = p.FxK; _pFxK.Value = _fxK;
                MarkEffect(); ApplyEffect();
            }

            // framing
            _crop = p.CropW > 0 ? new Rect(p.CropX, p.CropY, p.CropW, p.CropH) : null;
            _cropRot = _rot;
            _canvasA = p.CanvasA > 0 ? p.CanvasA : 0; _canvasBg = p.CanvasBg == "blur" ? "blur" : "black";   // canvas with edges (IP7)
            _clipFill = ClipFrame.NormFill(p.Fill) ?? ClipFrame.DefaultFill;   // UX round 2

            // smart tools and AI
            if (cur.Denoise != p.Denoise || cur.Normalize != p.Normalize || cur.Duck != p.Duck || cur.Stabilize != p.Stabilize || cur.Lut != p.Lut)
            {
                _denoise = p.Denoise; _normalize = p.Normalize; _duck = p.Duck; _stabilize = p.Stabilize; _lut = p.Lut;
                SyncTools();
            }
            if (J(cur.Ai) != J(p.Ai)) { _ai = p.Ai ?? new AiFx(); BuildAi(); }

            // track states (hidden / muted / locked)
            if (J(cur.Tracks) != J(p.Tracks))
            {
                _tracks.Clear();
                _tracks.AddRange((p.Tracks ?? new()).Select(t => t.Clone()));
                ApplyLayerGains(); UpdateMusicMute();
            }

            // layers: old settings are written to the same objects
            if (J(cur.Layers) != J(p.Layers) || !_layers.SequenceEqual(s.LayerRefs))
            {
                _dragL = null; _layerDragging = false;
                _layers.Clear();
                for (int i = 0; i < s.LayerRefs.Count; i++)
                {
                    var R = s.LayerRefs[i];
                    R.CopyFrom(s.LayerCopies[i]);
                    _layers.Add(R);
                }
                if (_selLayer != null && !_layers.Contains(_selLayer)) _selLayer = null;
                _selLayers.RemoveWhere(l => !_layers.Contains(l));
                if (_selLayer == null) _selLayer = _selLayers.FirstOrDefault();
                ApplyLayerGains();   // live volume (mute, track mute)
                RebuildVisuals(); CleanupPlayers(); RefreshLayerRows(); BuildEditor();
            }

            // subtitles
            bool styleChanged = J(cur.SubStyle) != J(p.SubStyle);
            if (styleChanged || J(cur.Subs) != J(p.Subs) || cur.SubFile != p.SubFile || cur.SubOffset != p.SubOffset || cur.SubBurn != p.SubBurn || cur.SubSaveSrt != p.SubSaveSrt)
            {
                _subs.Clear();
                foreach (var c in s.Subs) _subs.Add(c.Clone());
                if (p.SubStyle != null) _subStyle = p.SubStyle;
                _subFile = p.SubFile; _subOffset = p.SubOffset; _subBurn = p.SubBurn; _subSaveSrt = p.SubSaveSrt;
                if (styleChanged) SubStyleChanged(); else _subVis.St = _subStyle;
                BuildSubTab(); SyncSubTimeline();
                if (selSub >= 0 && selSub < _subs.Count) SelectSub(selSub, false);
            }

            // timeline and panels
            if (clipsMoved) { _curClip = -1; AfterClipsChanged(); }
            else { UpdateTransMarks(); ClipsListChanged(); }
            if (transChanged) { _transCts?.Cancel(); ScheduleTransPreview(); }
            LoadProjectLook();
            RefreshAll();
            SyncMediaUsage();
            UpdateExportNote();
            UpdateTitle();
        }
        finally { _undoMute--; }
    }

    // ================================================================ UI
    void UpdateUndoButtons()
    {
        SettleUndo(false);
        if (_pend == null) _undoTimer.Stop();
        if (BtnUndo == null) return;
        BtnUndo.IsEnabled = _undo.Count > 0;
        BtnRedo.IsEnabled = _redo.Count > 0;
        string ku = KeyMap.Pretty(KeyMap.Get("undo")), kr = KeyMap.Pretty(KeyMap.Get("redo"));
        BtnUndo.ToolTip = _undo.Count > 0 ? Loc.F("undo.tip_undo", _undo[^1].Label, ku) : Loc.F("undo.tip_nothing_undo", ku);
        BtnRedo.ToolTip = _redo.Count > 0 ? Loc.F("undo.tip_redo", _redo[^1].Label, kr) : Loc.F("undo.tip_nothing_redo", kr);
    }

    string UndoHeader => _undo.Count > 0 ? Loc.F("undo.header_undo_x", _undo[^1].Label) : Loc.T("undo.header_undo");
    string RedoHeader => _redo.Count > 0 ? Loc.F("undo.header_redo_x", _redo[^1].Label) : Loc.T("undo.header_redo");

    /// Adds undo, redo and the history list to a menu (project menu and timeline menu)
    void AddUndoMenuItems(ItemsControl m, bool withHistory)
    {
        SettleUndo(false);
        var u = new MenuItem { Header = UndoHeader, InputGestureText = KeyMap.Pretty(KeyMap.Get("undo")), IsEnabled = _loaded && _undo.Count > 0 };
        u.Click += (s, e) => Undo();
        var r = new MenuItem { Header = RedoHeader, InputGestureText = KeyMap.Pretty(KeyMap.Get("redo")), IsEnabled = _loaded && _redo.Count > 0 };
        r.Click += (s, e) => Redo();
        m.Items.Add(u); m.Items.Add(r);
        if (!withHistory) return;
        var h = new MenuItem { Header = Loc.T("undo.history"), ToolTip = Loc.T("undo.history_tip") };
        for (int i = _redo.Count - 1, shown = 0; i >= 0 && shown < 10; i--, shown++)
        {
            int n = _redo.Count - i;
            var mi = new MenuItem { Header = "↷ " + _redo[i].Label, ToolTip = Loc.T("undo.redoable"), Opacity = 0.7 };
            mi.Click += (s, e) => UndoRedo(false, n);
            h.Items.Add(mi);
        }
        if (_redo.Count > 0 && _undo.Count > 0) h.Items.Add(new Separator());
        for (int i = _undo.Count - 1, shown = 0; i >= 0 && shown < 30; i--, shown++)
        {
            int n = _undo.Count - i;
            var mi = new MenuItem { Header = _undo[i].Label, InputGestureText = n == 1 ? KeyMap.Pretty(KeyMap.Get("undo")) : Loc.F("undo.n_steps", n) };
            mi.Click += (s, e) => UndoRedo(true, n);
            h.Items.Add(mi);
        }
        h.IsEnabled = _loaded && h.Items.Count > 0;
        m.Items.Add(h);
    }

    /// Undo record before a checkbox changes by user click (for cases reading IsChecked directly)
    void UndoBeforeToggle(ToggleButton t, Func<bool, string> label)
    {
        t.PreviewMouseLeftButtonDown += (s, e) => { if (t.IsEnabled) PushUndo(label(t.IsChecked != true)); };
        t.PreviewKeyDown += (s, e) => { if (e.Key == Key.Space && t.IsEnabled) PushUndo(label(t.IsChecked != true)); };
    }

    /// Undo record before a slider row changes by the user (drag / typing is one step)
    void UndoParam(ParamRow p, Func<string> label, Func<object> key = null)
    {
        p.BeforeChange += () => PushUndo(label(), key?.Invoke() ?? p);
    }
}
