using System.Drawing.Drawing2D;
using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>목록의 초점을 칸 하나가 아니라 줄 전체에 그린다.</summary>
internal static class RowFocus
{
    public static void Paint(DataGridView list, DataGridViewRowPostPaintEventArgs e, WidgetPalette palette)
    {
        if (!list.Focused || e.RowIndex != list.CurrentCellAddress.Y) return;
        Rectangle row = list.GetRowDisplayRectangle(e.RowIndex, cutOverflow: false);
        using var pen = new Pen(palette.IsHighContrast ? palette.OnPrimary : palette.FocusRing, list.LogicalToDeviceUnits(2)) { Alignment = PenAlignment.Inset };
        e.Graphics.DrawRectangle(pen, row.X, row.Y, row.Width - 1, row.Height - 1);
    }

    /// <summary>초점이 오가면 칸 하나가 아니라 줄 전체를 다시 그린다.</summary>
    public static void Watch(DataGridView list)
    {
        void Redraw(object? sender, EventArgs e)
        {
            if (list.CurrentCellAddress.Y >= 0) list.InvalidateRow(list.CurrentCellAddress.Y);
        }

        list.GotFocus += Redraw;
        list.LostFocus += Redraw;
    }
}
