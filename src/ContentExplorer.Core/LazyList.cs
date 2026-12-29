using System.Collections;
using System.Collections.Specialized;

namespace ContentExplorer.Core;

/// <summary>A read-only list whose lines are made when they are asked for. The window's list control takes an IList and
/// reads only the lines it shows, so a list of millions costs only what is looked at.</summary>
public abstract class LazyList<T> : IReadOnlyList<T>, IList, INotifyCollectionChanged where T : class
{
    /// <summary>How many lines it has now.</summary>
    public int Count { get; protected set; }

    public abstract T this[int index] { get; }

    /// <summary>A line's place, or -1 when it isn't shown.</summary>
    public abstract int IndexOf(T line);

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    /// <summary>True while Refresh runs. The list control then selects the lines that were selected again, and says so as
    /// if they were picked.</summary>
    public bool Refreshing { get; private set; }

    /// <summary>Has every line on the screen read again.</summary>
    public void Refresh()
    {
        Refreshing = true;
        try { CollectionChanged?.Invoke(this, new(NotifyCollectionChangedAction.Reset)); }
        finally { Refreshing = false; }
    }

    /// <summary>The heading that a line is under: the last one that starts at the line or before it.</summary>
    protected static THeading HeadingOf<THeading>(IReadOnlyList<THeading> headings, Func<THeading, int> start, int index)
    {
        int low = 0, high = headings.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (start(headings[middle]) <= index) low = middle; else high = middle - 1;
        }
        return headings[low];
    }

    public IEnumerator<T> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    bool IList.IsReadOnly => true;
    bool IList.IsFixedSize => false;
    bool IList.Contains(object? value) => value is T line && IndexOf(line) >= 0;
    int IList.IndexOf(object? value) => value is T line ? IndexOf(line) : -1;
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    void ICollection.CopyTo(Array array, int index)
    {
        foreach (var line in this) array.SetValue(line, index++);
    }
}
