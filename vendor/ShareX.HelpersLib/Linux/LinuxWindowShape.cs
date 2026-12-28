// ShareX Linux: window shapes through the X11 Shape extension, in place of SetWindowRgn. GPL-3.0-or-later.
#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ShareX.HelpersLib;

public static class LinuxWindowShape
{
    private const int ShapeBounding = 0, ShapeInput = 2, ShapeSet = 0;

    /// <summary>The four edges of a hollow frame. The aperture is left out so clicks and captures pass through it.</summary>
    public static Rectangle[] Frame(Rectangle outer, int border) =>
    [
        new(outer.X, outer.Y, outer.Width, border),
        new(outer.X, outer.Bottom - border, outer.Width, border),
        new(outer.X, outer.Y + border, border, outer.Height - border * 2),
        new(outer.Right - border, outer.Y + border, border, outer.Height - border * 2)
    ];

    /// <summary>Limits a window to the given physical-pixel rectangles. With clickThrough it also ignores the mouse.</summary>
    public static bool Set(nint window, IEnumerable<Rectangle> visible, bool clickThrough = false)
    {
        List<XRectangle> list = [];
        foreach (Rectangle r in visible)
            if (r.Width > 0 && r.Height > 0) list.Add(new() { X = (short)r.X, Y = (short)r.Y, Width = (ushort)r.Width, Height = (ushort)r.Height });
        XRectangle[] rectangles = list.ToArray();
        return X11.Use((d, _) =>
        {
            try
            {
                XShapeCombineRectangles(d, window, ShapeBounding, 0, 0, rectangles, rectangles.Length, ShapeSet, 0);
                XShapeCombineRectangles(d, window, ShapeInput, 0, 0, rectangles, clickThrough ? 0 : rectangles.Length, ShapeSet, 0);
                return true;
            }
            catch (DllNotFoundException) { return false; }
        }, false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XRectangle { public short X, Y; public ushort Width, Height; }

    [DllImport("libXext.so.6")]
    private static extern void XShapeCombineRectangles(nint d, nint window, int kind, int x, int y, XRectangle[] rectangles, int count, int operation, int ordering);
}
