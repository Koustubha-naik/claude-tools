using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace OSCPReportWriter;

/// <summary>
/// Tables in the editor (FlowDocument <see cref="Table"/>). The first row is a header row when it has a
/// background; the PDF prints it bold and repeats it on every page the table spans.
/// </summary>
public static class TableHelper
{
    static readonly Brush BorderBrush = DocHelper.FrozenBrush(Color.FromRgb(0xBF, 0xBF, 0xBF));
    static readonly Brush HeaderBrush = DocHelper.FrozenBrush(Color.FromRgb(0xE4, 0xEB, 0xF5));

    public static Table Create(int rows, int cols, bool header)
    {
        var t = new Table
        {
            CellSpacing = 0,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(0.5),
            Margin = new Thickness(0, 4, 0, 10),
        };
        for (int c = 0; c < cols; c++) t.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        t.RowGroups.Add(group);
        for (int r = 0; r < rows; r++) group.Rows.Add(NewRow(cols));
        SetHeader(t, header);
        return t;
    }

    public static TableRow NewRow(int cols)
    {
        var row = new TableRow();
        for (int c = 0; c < cols; c++) row.Cells.Add(NewCell());
        return row;
    }

    public static TableCell NewCell()
    {
        var p = DocHelper.NewParagraph("", BlockStyle.Normal);
        p.Margin = new Thickness(0);
        return new TableCell(p)
        {
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(6, 3, 6, 3),
        };
    }

    public static IEnumerable<TableRow> Rows(Table t) => t.RowGroups.SelectMany(g => g.Rows);

    public static int ColumnCount(Table t) =>
        Math.Max(t.Columns.Count, Rows(t).Select(r => r.Cells.Count).DefaultIfEmpty(0).Max());

    public static bool HasHeader(Table t) => Rows(t).FirstOrDefault()?.Background != null;

    public static void SetHeader(Table t, bool on)
    {
        if (Rows(t).FirstOrDefault() is not { } first) return;
        if (on) first.Background = HeaderBrush;
        else first.ClearValue(TextElement.BackgroundProperty);
    }

    /// <summary>The table, row and cell the given position is in (the innermost table), or null.</summary>
    public static (Table Table, TableRow Row, TableCell Cell)? At(TextPointer? pos)
    {
        DependencyObject? d = pos?.Parent;
        while (d is TextElement e)
        {
            if (e is TableCell cell && cell.Parent is TableRow row && row.Parent is TableRowGroup g && g.Parent is Table t)
                return (t, row, cell);
            d = e.Parent;
        }
        return null;
    }

    /// <summary>Adds a column at <paramref name="index"/> (0 = before the first column).</summary>
    public static void InsertColumn(Table t, int index)
    {
        int cols = ColumnCount(t);
        index = Math.Clamp(index, 0, cols);
        t.Columns.Insert(Math.Min(index, t.Columns.Count), new TableColumn());
        foreach (var row in Rows(t))
        {
            var cell = NewCell();
            if (index < row.Cells.Count) row.Cells.Insert(index, cell);
            else row.Cells.Add(cell);
        }
    }

    /// <summary>Removes the column at <paramref name="index"/>. Returns false when the table has no columns left.</summary>
    public static bool RemoveColumn(Table t, int index)
    {
        foreach (var row in Rows(t))
            if (index < row.Cells.Count) row.Cells.RemoveAt(index);
        if (t.Columns.Count > 0) t.Columns.RemoveAt(Math.Min(index, t.Columns.Count - 1));
        return ColumnCount(t) > 0;
    }

    // ----- edits used by the editor's Table menu; each returns the cell the cursor should go to -----

    public static (int Row, int Col) IndexOf(Table t, TableRow row, TableCell cell) =>
        (Rows(t).ToList().IndexOf(row), row.Cells.IndexOf(cell));

    public static TableCell? AddRow(Table t, TableRow row, TableCell cell, bool below)
    {
        if (row.Parent is not TableRowGroup g) return null;
        bool header = HasHeader(t);
        var (r, c) = IndexOf(t, row, cell);
        var added = NewRow(ColumnCount(t));
        g.Rows.Insert(below ? g.Rows.IndexOf(row) + 1 : g.Rows.IndexOf(row), added);
        if (r == 0 && !below && header)
        {
            // the header look belongs to the first row
            row.ClearValue(TextElement.BackgroundProperty);
            SetHeader(t, true);
        }
        return added.Cells[Math.Min(c, added.Cells.Count - 1)];
    }

    public static TableCell? AddColumn(Table t, TableRow row, TableCell cell, bool right)
    {
        var (r, c) = IndexOf(t, row, cell);
        InsertColumn(t, right ? c + 1 : c);
        return CellAt(t, r, right ? c + 1 : c);
    }

    /// <summary>Returns null when it was the last row (the caller deletes the table instead).</summary>
    public static TableCell? DeleteRow(Table t, TableRow row, TableCell cell)
    {
        if (Rows(t).Count() <= 1) return null;
        bool header = HasHeader(t);
        var (r, c) = IndexOf(t, row, cell);
        ((TableRowGroup)row.Parent).Rows.Remove(row);
        if (r == 0) SetHeader(t, header);
        return CellAt(t, r, c);
    }

    /// <summary>Returns null when it was the last column (the caller deletes the table instead).</summary>
    public static TableCell? DeleteColumn(Table t, TableRow row, TableCell cell)
    {
        if (ColumnCount(t) <= 1) return null;
        var (r, c) = IndexOf(t, row, cell);
        RemoveColumn(t, c);
        return CellAt(t, r, c);
    }

    public static TableCell? CellAt(Table t, int rowIndex, int colIndex)
    {
        var rows = Rows(t).ToList();
        if (rows.Count == 0) return null;
        var row = rows[Math.Clamp(rowIndex, 0, rows.Count - 1)];
        if (row.Cells.Count == 0) return null;
        return row.Cells[Math.Clamp(colIndex, 0, row.Cells.Count - 1)];
    }
}
