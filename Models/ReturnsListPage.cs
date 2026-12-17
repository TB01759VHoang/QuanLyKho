namespace QuanLyKho.Models;

public sealed record ReturnsListPage(string Kind, IReadOnlyList<ReturnSummary> Items, IReadOnlyList<ReturnSource> Sources, ListFilter Filter);
