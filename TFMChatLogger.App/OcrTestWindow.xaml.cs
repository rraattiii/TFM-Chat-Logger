using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TFMChatLogger.Core;
using MouseButtonEventArgs=System.Windows.Input.MouseButtonEventArgs;
using MouseEventArgs=System.Windows.Input.MouseEventArgs;
using Point=System.Windows.Point;
using Size=System.Windows.Size;
namespace TFMChatLogger.App;
public partial class OcrTestWindow : Window
{
    private readonly OcrTestViewModel _viewModel;
    private Point? _dragStart;
    public OcrTestWindow(OcrTestViewModel viewModel)
    {
        InitializeComponent(); _viewModel=viewModel; DataContext=viewModel;
        _viewModel.PropertyChanged+=OnViewModelChanged;
    }
    private void OnViewModelChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OcrTestViewModel.CalibrationPreview) or nameof(OcrTestViewModel.X) or
            nameof(OcrTestViewModel.Y) or nameof(OcrTestViewModel.Width) or nameof(OcrTestViewModel.Height))
            UpdateSelection();
    }
    private Size CalibrationImageSize => _viewModel.CalibrationPreview is { } preview
        ? new Size(preview.PixelWidth,preview.PixelHeight) : new Size();
    private void UpdateSelection()
    {
        if (_viewModel.CalibrationPreview is null) { CalibrationSelection.Visibility=Visibility.Collapsed; return; }
        DrawSelection(new ChatRegion(_viewModel.X/100,_viewModel.Y/100,_viewModel.Width/100,_viewModel.Height/100));
    }
    private void CalibrationSurfaceSizeChanged(object sender,SizeChangedEventArgs e) => UpdateSelection();
    private void DrawSelection(ChatRegion region)
    {
        var bounds=CalibrationGeometry.ImageBounds(new Size(CalibrationSurface.ActualWidth,CalibrationSurface.ActualHeight),CalibrationImageSize);
        if (bounds.IsEmpty || !region.IsValid) { CalibrationSelection.Visibility=Visibility.Collapsed; return; }
        Canvas.SetLeft(CalibrationSelection,bounds.Left+region.X*bounds.Width);
        Canvas.SetTop(CalibrationSelection,bounds.Top+region.Y*bounds.Height);
        CalibrationSelection.Width=region.Width*bounds.Width;
        CalibrationSelection.Height=region.Height*bounds.Height;
        CalibrationSelection.Visibility=Visibility.Visible;
    }
    private void CalibrationMouseDown(object sender,MouseButtonEventArgs e)
    {
        if (_viewModel.CalibrationPreview is null) return;
        var point=e.GetPosition(CalibrationSurface);
        var bounds=CalibrationGeometry.ImageBounds(new Size(CalibrationSurface.ActualWidth,CalibrationSurface.ActualHeight),CalibrationImageSize);
        if (!bounds.Contains(point)) return;
        _dragStart=point;
        CalibrationSurface.CaptureMouse();
        e.Handled=true;
    }
    private void CalibrationMouseMove(object sender,MouseEventArgs e)
    {
        if (_dragStart is not { } start) return;
        var region=CalibrationGeometry.FromDrag(new Size(CalibrationSurface.ActualWidth,CalibrationSurface.ActualHeight),
            CalibrationImageSize,start,e.GetPosition(CalibrationSurface));
        if (region is not null) DrawSelection(region);
    }
    private void CalibrationMouseUp(object sender,MouseButtonEventArgs e)
    {
        if (_dragStart is not { } start) return;
        _dragStart=null;
        CalibrationSurface.ReleaseMouseCapture();
        var region=CalibrationGeometry.FromDrag(new Size(CalibrationSurface.ActualWidth,CalibrationSurface.ActualHeight),
            CalibrationImageSize,start,e.GetPosition(CalibrationSurface));
        if (region is not null) _viewModel.SetRegionFromSelection(region);
        e.Handled=true;
    }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _viewModel.PropertyChanged-=OnViewModelChanged;
        _viewModel.StopCommand.Execute(null);
        base.OnClosing(e);
    }
}
