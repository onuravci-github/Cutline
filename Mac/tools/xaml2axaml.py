"""Makes Mac/MainWindow.axaml from the Windows app's MainWindow.xaml, so there is one main window for both systems.

  python Mac/tools/xaml2axaml.py [--check]

Run it after every change in MainWindow.xaml. --check only says whether the file is up to date (exit code 1 if not).
Styles are not converted: the Mac versions of the styles in App.xaml are in Mac/App.axaml, under the same names.
"""
import re, sys, os
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..')
OUT = os.path.join(ROOT, 'Mac', 'MainWindow.axaml')
src = open(os.path.join(ROOT, 'MainWindow.xaml'), encoding='utf-8-sig').read().replace('\r\n', '\n')

# ---------------------------------------------------------------- pieces with their own Mac form
src = re.sub(r'\s*<WindowChrome\.WindowChrome>.*?</WindowChrome\.WindowChrome>', '', src, flags=re.S)
# splitter looks: themes SplitterRows / SplitterColumns in App.axaml
src = re.sub(r'(<GridSplitter\b[^>]*ResizeDirection="Rows"[^>]*)>\s*<GridSplitter\.Template>.*?</GridSplitter\.Template>\s*</GridSplitter>', r'\1 Style="{StaticResource SplitterRows}"/>', src, flags=re.S)
src = re.sub(r'(<GridSplitter\b[^>]*ResizeDirection="Columns"[^>]*)>\s*<GridSplitter\.Template>.*?</GridSplitter\.Template>\s*</GridSplitter>', r'\1 Style="{StaticResource SplitterColumns}"/>', src, flags=re.S)
src = re.sub(r'(<GridSplitter x:Name="MediaSplitter"[^>]*?)/>', r'\1 Style="{StaticResource SplitterColumns}"/>', src, flags=re.S)
# the timeline's wider scroll bar: class "wide" (App.axaml)
src = re.sub(r'\s*<!--[^>]*UX round 1\) -->\s*<ScrollViewer\.Resources>.*?</ScrollViewer\.Resources>', '', src, flags=re.S)
src = src.replace('<ScrollViewer x:Name="TLVScroll"', '<ScrollViewer x:Name="TLVScroll" Classes="wide"')
# elements with a LayoutTransform get the control that does it
src = src.replace('  <Grid x:Name="Root">', '  <LayoutTransformControl>\n  <Grid x:Name="Root">')
src = re.sub(r'</Grid>\s*</Window>\s*$', '</Grid>\n  </LayoutTransformControl>\n</Window>\n', src)
a = src.index('<Grid x:Name="VideoHost"'); b = src.index('</Grid>', a) + len('</Grid>')
src = src[:a] + '<LayoutTransformControl x:Name="VideoHostBox">' + src[a:b] + '</LayoutTransformControl>' + src[b:]
# title bar: the Mac's own window buttons are on the left
src = src.replace('<Grid Grid.Row="0">\n      <StackPanel Orientation="Horizontal" VerticalAlignment="Center" Margin="14,0,0,0">',
                  '<Grid x:Name="TitleBar" Grid.Row="0" Background="Transparent">\n      <StackPanel x:Name="TitleLeft" Orientation="Horizontal" VerticalAlignment="Center" Margin="14,0,0,0">')

# ---------------------------------------------------------------- Mac sizes (_Brand/MAC-UI.md): a 52 high bar, larger logo, icons and texts in it
def mac(a, b, n=1):
    global src
    if src.count(a) != n: sys.exit(f'xaml2axaml: found {src.count(a)} times instead of {n}: {a}')
    src = src.replace(a, b)
BAR = 52
mac('<RowDefinition Height="46"/>', f'<RowDefinition Height="{BAR}"/>')
top, rest = src[:src.index('<!-- ================= Middle area')], src[src.index('<!-- ================= Middle area'):]
src = top
mac('Width="24" Height="24"', 'Width="28" Height="28"')
mac('FontWeight="SemiBold" FontSize="14" Margin="9,0,0,0"', 'FontWeight="SemiBold" FontSize="16" Margin="10,0,0,0"')
mac("Height=\"32\"", "Height=\"34\" FontSize=\"14\"")
src = re.sub(r'(<Button x:Name="Btn(?:Undo|Redo)" [^>]*?)FontSize="13"', r'\1Width="36" Height="36" FontSize="18" Margin="0,0,4,0"', src)
src = re.sub(r'(<Button x:Name="Btn(?:Settings|Help|ExportTop)" )', r'\1Height="34" VerticalAlignment="Center" FontSize="14" ', src)
src = re.sub(r'(<TextBlock Text="&#xE(?:713|897|898);"[^>]*?)FontSize="13"', r'\1FontSize="16"', src)
mac('Margin="0,0,10,0" Padding="16,0"', 'Margin="0,0,12,0" Padding="16,0"')
src = src + rest
# "Don't save" stands alone at the left
mac('<StackPanel Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,22,0,0">\n            <Button x:Name="DlgCancel"', '<DockPanel LastChildFill="False" Margin="0,22,0,0">\n            <Button x:Name="DlgCancel"')
a = src.index('<Button x:Name="DlgCancel"'); b = src.index('</StackPanel>', a)
d = re.findall(r'<Button x:Name="Dlg\w+"[^>]*/>', src[a:b]); assert len(d) == 3
dock = lambda s, side, w: re.sub(r'MinWidth="\d+"', f'MinWidth="{w}"', s).replace(' x:Name', f' DockPanel.Dock="{side}" x:Name')
src = src[:a] + '\n            '.join([dock(d[1], 'Left', 84), dock(d[2], 'Right', 90), dock(d[0], 'Right', 84)]) + '\n          </DockPanel>' + src[b + len('</StackPanel>'):]
# the timeline's toolbar and small buttons
src = re.sub(r'(<ToggleButton x:Name="Tgl(?:Crop|Snap|Link)"[^>]*?)Height="26"([^>]*?)FontSize="12"', r'\1Height="30"\2FontSize="13"', src)
mac('x:Name="TlHelp" Width="24" Height="24" CornerRadius="12"', 'x:Name="TlHelp" Width="28" Height="28" CornerRadius="14"')
src = re.sub(r'(<Button x:Name="Btn(?:Media|Panel)"[^>]*?)Width="16"', r'\1Width="28"', src)
src = re.sub(r'(<Button [^>]*?)Width="26"', r'\1Width="28"', src)
mac('<ColumnDefinition x:Name="MediaCol" Width="320" MinWidth="250"', '<ColumnDefinition x:Name="MediaCol" Width="360" MinWidth="290"')
src = re.sub(r'(<Button [^>]*?)Height="(2[2-7])"', r'\1Height="28"', src)
# no text to read below 12 (small signs from the icon font stay), controls 13
def size(m):
    v = float(m.group(1)); return f'FontSize="{12 if 9.5 <= v < 12 else 13 if v == 12.5 else m.group(1)}"'
src = re.sub(r'FontSize="([\d.]+)"', size, src)

DROP = {'WindowChrome.IsHitTestVisibleInChrome', 'UseLayoutRounding', 'TextOptions.TextFormattingMode', 'PanningMode', 'ToolTipService.ShowDuration', 'AllowDrop_', 'Icon'}
RENAME = {'ToolTip': 'ToolTip.Tip', 'ToolTipService.ShowOnDisabled': 'ToolTip.ShowOnDisabled', 'AllowDrop': 'DragDrop.AllowDrop'}
UNNAMED = {'RowDefinition', 'ColumnDefinition', 'MatrixTransform', 'TranslateTransform', 'Run'}   # reached through MainWindow.Names.cs

def tag(m):
    name, attrs, end = m.group(1), m.group(2), m.group(3)
    out = []
    def attr(k, v):
        if k in DROP: return
        if k == 'x:Name' and name in UNNAMED: return
        if k == 'Style': k = 'Theme'
        elif k == 'Visibility': k, v = 'IsVisible', {'Collapsed': 'False', 'Visible': 'True'}[v]
        elif k == 'RenderOptions.BitmapScalingMode': k = 'RenderOptions.BitmapInterpolationMode'
        elif name == 'Image' and k == 'Source': v = 'avares://Cutline/' + v
        elif k == 'Cursor': v = {'SizeNS': 'SizeNorthSouth', 'SizeWE': 'SizeWestEast'}.get(v, v)
        elif k == 'FontFamily' and 'Segoe Fluent Icons' in v: v = '{StaticResource Icons}'
        elif name == 'DrawingBrush' and k == 'Viewport': k = 'DestinationRect'
        elif name == 'DrawingBrush' and k == 'ViewportUnits': return
        elif name == 'TextBox' and k == 'VerticalScrollBarVisibility': k = 'ScrollViewer.VerticalScrollBarVisibility'
        k = RENAME.get(k, k)
        out.append((k, v))
    pos = 0; text = ''
    for am in re.finditer(r'(\s+)([\w:.]+)="([^"]*)"', attrs):
        n = len(out); attr(am.group(2), am.group(3))
        if len(out) > n: text += f'{am.group(1)}{out[-1][0]}="{out[-1][1]}"'
    if name in ('Image', 'TextBox'): name2 = 'w:' + name
    elif name == 'UniformGrid': name2 = 'p:UniformGrid'
    elif name == 'DropShadowEffect': name2 = 'DropShadowDirectionEffect'
    else: name2 = name
    if name == 'Window':
        text = text.replace('xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"', 'xmlns="https://github.com/avaloniaui"')
        text = text.replace('xmlns:l="clr-namespace:VideoEditor"', 'xmlns:l="clr-namespace:VideoEditor"\n        xmlns:w="clr-namespace:System.Windows.Controls"\n        xmlns:p="clr-namespace:System.Windows.Controls.Primitives"')
        text += '\n        ExtendClientAreaToDecorationsHint="True" ExtendClientAreaTitleBarHeightHint="' + str(BAR) + '"'
        name2 = 'win:Window'; text = text.replace('xmlns:x=', 'xmlns:win="clr-namespace:System.Windows"\n        xmlns:x=')
    return f'<{name2}{text}{end}>'

parts = re.split(r'(<!--.*?-->)', src, flags=re.S)
for i in range(0, len(parts), 2):
    p = re.sub(r'<([A-Za-z][\w:]*)((?:\s+[\w:.]+="[^"]*")*)(\s*/?)>', tag, parts[i])
    parts[i] = p.replace('</Image>', '</w:Image>').replace('</TextBox>', '</w:TextBox>').replace('</UniformGrid>', '</p:UniformGrid>').replace('</Window>', '</win:Window>')
out = ''.join(parts)
out = out.lstrip()
out = '<!-- Made by tools/xaml2axaml.py from ..\\MainWindow.xaml: change that file and run the tool, not this one. -->\n' + out
if '--check' in sys.argv:
    same = os.path.exists(OUT) and open(OUT, encoding='utf-8').read() == out
    print('MainWindow.axaml is up to date' if same else 'MainWindow.axaml is OLD: run python Mac/tools/xaml2axaml.py'); sys.exit(0 if same else 1)
open(OUT, 'w', encoding='utf-8', newline='\n').write(out)
named = re.findall(r'<(RowDefinition|ColumnDefinition|MatrixTransform|TranslateTransform|Run) x:Name="(\w+)"', src)
print('wrote', OUT, '- named parts for MainWindow.Names.cs:', named)
