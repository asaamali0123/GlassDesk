namespace GlassDesk.Web.Services.Dsa;

/// <summary>
/// A custom, zero-dependency generic binary min-heap priority queue.
/// Does NOT wrap or use System.Collections.Generic.PriorityQueue.
///
/// Time Complexities:
/// - Peek: O(1)
/// - Insert: O(log n)
/// - ExtractMin: O(log n)
/// - BuildHeap: O(n) (Floyd's bottom-up sift-down)
/// - Count / IsEmpty: O(1)
/// Space Complexity: O(n) contiguous array storage
/// </summary>
public class CustomBinaryHeap<TElement, TPriority> where TPriority : IComparable<TPriority>
{
    private struct HeapNode
    {
        public TElement Element;
        public TPriority Priority;

        public HeapNode(TElement element, TPriority priority)
        {
            Element = element;
            Priority = priority;
        }
    }

    private readonly List<HeapNode> _nodes;

    public int Count => _nodes.Count;
    public bool IsEmpty => _nodes.Count == 0;

    public CustomBinaryHeap()
    {
        _nodes = new List<HeapNode>();
    }

    public CustomBinaryHeap(int initialCapacity)
    {
        _nodes = new List<HeapNode>(Math.Max(0, initialCapacity));
    }

    private CustomBinaryHeap(List<HeapNode> clonedNodes)
    {
        _nodes = clonedNodes;
    }

    /// <summary>
    /// Builds a binary min-heap from an existing collection in linear O(n) time
    /// using Floyd's bottom-up heapification.
    /// </summary>
    public static CustomBinaryHeap<TElement, TPriority> BuildHeap(IEnumerable<(TElement Element, TPriority Priority)> items)
    {
        var heap = new CustomBinaryHeap<TElement, TPriority>();
        foreach (var item in items)
        {
            heap._nodes.Add(new HeapNode(item.Element, item.Priority));
        }

        for (int i = (heap._nodes.Count / 2) - 1; i >= 0; i--)
        {
            heap.SiftDown(i);
        }

        return heap;
    }

    public CustomBinaryHeap<TElement, TPriority> Clone()
    {
        return new CustomBinaryHeap<TElement, TPriority>(new List<HeapNode>(_nodes));
    }

    /// <summary>
    /// Returns the element with the minimum priority key without removing it. O(1) time.
    /// </summary>
    public TElement Peek()
    {
        if (_nodes.Count == 0)
        {
            throw new InvalidOperationException("The priority queue is empty.");
        }

        return _nodes[0].Element;
    }

    /// <summary>
    /// Inserts a new element into the binary heap with the specified priority. O(log n) time.
    /// </summary>
    public void Insert(TElement element, TPriority priority)
    {
        _nodes.Add(new HeapNode(element, priority));
        SiftUp(_nodes.Count - 1);
    }

    /// <summary>
    /// Removes and returns the element with the minimum priority key. O(log n) time.
    /// </summary>
    public TElement ExtractMin()
    {
        if (_nodes.Count == 0)
        {
            throw new InvalidOperationException("The priority queue is empty.");
        }

        var minElement = _nodes[0].Element;
        int lastIndex = _nodes.Count - 1;

        if (lastIndex == 0)
        {
            _nodes.RemoveAt(0);
            return minElement;
        }

        _nodes[0] = _nodes[lastIndex];
        _nodes.RemoveAt(lastIndex);
        SiftDown(0);

        return minElement;
    }

    /// <summary>
    /// Returns all elements in priority-extracted order. O(n log n) time.
    /// </summary>
    public List<TElement> ExtractAllInOrder()
    {
        var result = new List<TElement>(_nodes.Count);
        while (!IsEmpty)
        {
            result.Add(ExtractMin());
        }
        return result;
    }

    public void Clear()
    {
        _nodes.Clear();
    }

    private void SiftUp(int index)
    {
        while (index > 0)
        {
            int parentIndex = (index - 1) / 2;
            if (_nodes[index].Priority.CompareTo(_nodes[parentIndex].Priority) < 0)
            {
                (_nodes[index], _nodes[parentIndex]) = (_nodes[parentIndex], _nodes[index]);
                index = parentIndex;
            }
            else
            {
                break;
            }
        }
    }

    private void SiftDown(int index)
    {
        int count = _nodes.Count;

        while (true)
        {
            int leftChildIndex = (2 * index) + 1;
            int rightChildIndex = leftChildIndex + 1;
            int smallestIndex = index;

            if (leftChildIndex < count && _nodes[leftChildIndex].Priority.CompareTo(_nodes[smallestIndex].Priority) < 0)
            {
                smallestIndex = leftChildIndex;
            }

            if (rightChildIndex < count && _nodes[rightChildIndex].Priority.CompareTo(_nodes[smallestIndex].Priority) < 0)
            {
                smallestIndex = rightChildIndex;
            }

            if (smallestIndex == index)
            {
                break;
            }

            (_nodes[index], _nodes[smallestIndex]) = (_nodes[smallestIndex], _nodes[index]);
            index = smallestIndex;
        }
    }
}