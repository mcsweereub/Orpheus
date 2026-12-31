namespace Orpheus.Models;

/// <summary>One to-do. Saved as JSON in the "items" setting of the "todo" store, so renaming a property loses saved lists.</summary>
public class TodoItem
{
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}
