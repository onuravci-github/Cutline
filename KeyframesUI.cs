using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;

namespace VideoEditor;

/// Keyframe section of the layer editor; edits automatically become a keyframe at the playhead
public partial class MainWindow
{
    double KeyTol => Math.Max(0.02, FrameT * 0.6);

    /// If the layer has keyframes, writes the change into the keyframe at the playhead
    void AutoKey(OverlayLayer L)
    {
        if (L == null || !KeyAnim.Has(L)) return;
        double rel = Math.Clamp(OutNow - L.Start, 0, L.End - L.Start);
        KeyAnim.Upsert(L, rel, KeyTol);
        RefreshLayerBars();
        if (L == _selLayer) RefreshKeyList();
    }

    StackPanel _keyList;

    void AddKeyEditor(OverlayLayer L)
    {
        _editorHost.Children.Add(SecTitle(Loc.T("kf.section"), 10));
        var row = new UniformGrid2();
        var add = IconTextBtn("", Loc.T("kf.add"), () =>
        {
            if (OutNow < L.Start - 1e-3 || OutNow > L.End + 1e-3) { Toast(Loc.T("kf.playhead_outside")); return; }
            PushUndo(Loc.T("kf.added"));
            // also store the starting values in a first keyframe (the animation starts from there)
            if (!KeyAnim.Has(L) && OutNow - L.Start > KeyTol) KeyAnim.Upsert(L, 0, KeyTol);
            KeyAnim.Upsert(L, Math.Clamp(OutNow - L.Start, 0, L.End - L.Start), KeyTol);
            RefreshLayerBars(); RefreshKeyList();
            Toast(Loc.T("kf.added"));
        }, new Thickness(0, 0, 3, 0));
        var clr = IconTextBtn("", Loc.T("kf.delete_all"), () =>
        {
            if (!KeyAnim.Has(L)) return;
            PushUndo(Loc.T("kf.removed"));
            KeyAnim.ToFirst(L);   // the layer returns to its first-keyframe state (not the interpolated value at the playhead)
            L.Keys.Clear(); RefreshLayerBars(); RefreshKeyList(); UpdateEditorFields(); UpdateOverlays(); Toast(Loc.T("kf.removed"));
        }, new Thickness(3, 0, 0, 0));
        row.Add(add, clr);
        _editorHost.Children.Add(row.Grid);
        _keyList = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _editorHost.Children.Add(_keyList);
        _editorHost.Children.Add(InfoLine(Loc.T("kf.hint"), 11, new Thickness(0, 6, 0, 0), Loc.T("kf.hint_detail")));
        RefreshKeyList();
    }

    void RefreshKeyList()
    {
        var L = _selLayer;
        if (_keyList == null || L == null) return;
        _keyList.Children.Clear();
        if (!KeyAnim.Has(L)) return;
        foreach (var k in L.Keys.ToList())
        {
            var key = k;
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = "◆", Foreground = (Brush)FindResource("Accent"), Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            var t = new TextBlock { Text = Loc.F("kf.row", TimeFmt.Fmt(L.Start + k.T), k.X * 100, k.Y * 100, k.Scale * 100, k.Rotation, k.Opacity * 100), FontSize = Fs(11.5), Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Cursor = PressCursor, ToolTip = Loc.T("kf.go_to") };
            t.MouseLeftButtonUp += (s, e) => Seek(OutToSrc(L.Start + key.T));
            Grid.SetColumn(t, 1); g.Children.Add(t);
            var del = SmallIcon("", Loc.T("kf.delete_one"), () =>
            {
                PushUndo(Loc.T("kf.deleted"));
                if (L.Keys.Count == 1) KeyAnim.ToFirst(L);   // last keyframe: the layer keeps that keyframe's state
                L.Keys.Remove(key); RefreshLayerBars(); RefreshKeyList(); UpdateEditorFields(); UpdateOverlays();
            }, 22);
            Grid.SetColumn(del, 2); g.Children.Add(del);
            _keyList.Children.Add(g);
        }
    }
}
