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
        text += '\n        ExtendClientAreaToDecorationsHint="True" ExtendClientAreaTitleBarHeightHint="46"'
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
