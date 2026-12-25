using System.Collections;

namespace Slightshot.Core;

// Only committed marks enter history. Supports undo/redo across add, move,
// edit and delete while preserving exact annotation objects and order.
public sealed class AnnotationHistory : IReadOnlyList<Annotation>
{
    private readonly List<Annotation> committed = [];
    private readonly Stack<Annotation[]> undoStack = [];
    private readonly Stack<Annotation[]> redoStack = [];
    public int Count => committed.Count;
    public Annotation this[int index] => committed[index];
    public bool CanUndo => undoStack.Count > 0;
    public bool CanRedo => redoStack.Count > 0;

    public void Add(Annotation annotation)
    {
        undoStack.Push(committed.ToArray());
        committed.Add(annotation);
        redoStack.Clear();
    }

    public void AddRange(IEnumerable<Annotation> annotations)
    {
        foreach (var annotation in annotations) Add(annotation);
    }

    public bool RemoveAt(int index)
    {
        if (index < 0 || index >= committed.Count) return false;
        undoStack.Push(committed.ToArray());
        committed.RemoveAt(index);
        redoStack.Clear();
        return true;
    }

    public bool ReplaceAt(int index, Annotation replacement)
    {
        if (index < 0 || index >= committed.Count) return false;
        if (ReferenceEquals(committed[index], replacement) || Equals(committed[index], replacement)) return false;
        undoStack.Push(committed.ToArray());
        committed[index] = replacement;
        redoStack.Clear();
        return true;
    }

    // Preview an in-progress move without recording an undo step per mouse tick.
    public void PreviewReplaceAt(int index, Annotation replacement)
    {
        if (index < 0 || index >= committed.Count) return;
        committed[index] = replacement;
    }

    // Commit a drag move with the original snapshot captured before dragging began.
    public void CommitSnapshot(Annotation[] before)
    {
        if (before.SequenceEqual(committed)) return;
        undoStack.Push(before);
        redoStack.Clear();
    }

    public Annotation[] Snapshot() => committed.ToArray();

    public bool Undo()
    {
        if (!undoStack.TryPop(out var previous)) return false;
        redoStack.Push(committed.ToArray());
        committed.Clear();
        committed.AddRange(previous);
        return true;
    }

    public bool Redo()
    {
        if (!redoStack.TryPop(out var next)) return false;
        undoStack.Push(committed.ToArray());
        committed.Clear();
        committed.AddRange(next);
        return true;
    }

    public void Clear()
    {
        committed.Clear();
        undoStack.Clear();
        redoStack.Clear();
    }

    public void DiscardRedo() => redoStack.Clear();

    public IEnumerator<Annotation> GetEnumerator() => committed.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
