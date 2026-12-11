using System.Windows;
using TFMChatLogger.Core;
using Point=System.Windows.Point;
using Rect=System.Windows.Rect;
using Size=System.Windows.Size;

namespace TFMChatLogger.App;

public static class CalibrationGeometry
{
    public static Rect ImageBounds(Size viewport, Size image)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0 || image.Width <= 0 || image.Height <= 0) return Rect.Empty;
        var scale = Math.Min(viewport.Width / image.Width, viewport.Height / image.Height);
        var width = image.Width * scale;
        var height = image.Height * scale;
        return new Rect((viewport.Width-width)/2, (viewport.Height-height)/2, width, height);
    }

    public static ChatRegion? FromDrag(Size viewport, Size image, Point start, Point end)
    {
        var bounds=ImageBounds(viewport,image);
        if (bounds.IsEmpty || !bounds.Contains(start)) return null;
        var x1=Math.Clamp(start.X,bounds.Left,bounds.Right);
        var y1=Math.Clamp(start.Y,bounds.Top,bounds.Bottom);
        var x2=Math.Clamp(end.X,bounds.Left,bounds.Right);
        var y2=Math.Clamp(end.Y,bounds.Top,bounds.Bottom);
        if (Math.Abs(x2-x1)<5 || Math.Abs(y2-y1)<5) return null;
        return new ChatRegion((Math.Min(x1,x2)-bounds.Left)/bounds.Width,
            (Math.Min(y1,y2)-bounds.Top)/bounds.Height,
            Math.Abs(x2-x1)/bounds.Width,Math.Abs(y2-y1)/bounds.Height);
    }
}
