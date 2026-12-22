using Avalonia.Controls.Documents;

namespace VideoEditor;

/// <summary>Named parts of MainWindow.xaml that are not controls: Avalonia makes no fields for them (xaml2axaml.py lists them).</summary>
public partial class MainWindow
{
    RowDefinition TimelineRow => Root.RowDefinitions[3];
    ColumnDefinition MediaCol => MidGrid.ColumnDefinitions[0];
    ColumnDefinition MediaSplitCol => MidGrid.ColumnDefinitions[1];
    ColumnDefinition SplitCol => MidGrid.ColumnDefinitions[3];
    ColumnDefinition RightCol => MidGrid.ColumnDefinitions[4];
    MatrixTransform StageXf => (MatrixTransform)OuterHost.RenderTransform;
    TranslateTransform ToastSlide => (TranslateTransform)ToastBox.RenderTransform;
    Run ExCopyNote => (Run)((TextBlock)ChkCopy.Content).Inlines[2];
}
