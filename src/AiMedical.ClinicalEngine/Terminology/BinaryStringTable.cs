using System.Text;

namespace AiMedical.ClinicalEngine.Terminology;

/// <summary>
/// Zero-per-entry-allocation UTF-8 string table ported from <c>mirobody/_strtab.py</c> (<c>SPEC-08</c> &amp; <c>SPEC-09</c>).
/// Stores <c>N</c> sorted UTF-8 strings inside one contiguous byte buffer plus an <c>(N + 1)</c> offset array,
/// performing binary search directly over <see cref="ReadOnlySpan{T}"/> slices without materializing managed <see cref="string"/> objects.
/// </summary>
public sealed class BinaryStringTable
{
    private readonly byte[] _blob;
    private readonly int[] _offsets;

    /// <summary>
    /// Initializes a new instance of the <see cref="BinaryStringTable"/> class from pre-sorted UTF-8 bytes and offsets.
    /// </summary>
    /// <param name="blob">Contiguous UTF-8 byte buffer.</param>
    /// <param name="offsets">Offset array of length <c>Count + 1</c>.</param>
    public BinaryStringTable(byte[] blob, int[] offsets)
    {
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentNullException.ThrowIfNull(offsets);
        if (offsets.Length == 0)
        {
            throw new ArgumentException("Offsets array must contain at least one element.", nameof(offsets));
        }

        _blob = blob;
        _offsets = offsets;
    }

    /// <summary>
    /// Gets the number of entries in the table.
    /// </summary>
    public int Count => _offsets.Length - 1;

    /// <summary>
    /// Builds a sorted <see cref="BinaryStringTable"/> and returns the permutation mapping sorted index to original index.
    /// </summary>
    /// <param name="entries">Input strings.</param>
    /// <returns>The constructed <see cref="BinaryStringTable"/> and the sorted-to-original index map.</returns>
    public static (BinaryStringTable Table, int[] SortedToOriginal) BuildSorted(IReadOnlyList<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        int count = entries.Count;
        byte[][] encoded = new byte[count][];
        int[] order = new int[count];
        long totalBytes = 0;

        for (int i = 0; i < count; i++)
        {
            encoded[i] = Encoding.UTF8.GetBytes(entries[i]);
            order[i] = i;
            totalBytes += encoded[i].Length;
        }

        Array.Sort(order, (a, b) => encoded[a].AsSpan().SequenceCompareTo(encoded[b].AsSpan()));

        byte[] blob = new byte[totalBytes];
        int[] offsets = new int[count + 1];
        int cursor = 0;
        for (int sortedIdx = 0; sortedIdx < count; sortedIdx++)
        {
            offsets[sortedIdx] = cursor;
            byte[] slice = encoded[order[sortedIdx]];
            slice.CopyTo(blob.AsSpan(cursor));
            cursor += slice.Length;
        }

        offsets[count] = cursor;
        return (new BinaryStringTable(blob, offsets), order);
    }

    /// <summary>
    /// Returns the raw UTF-8 byte slice for entry <paramref name="index"/>.
    /// </summary>
    /// <param name="index">Zero-based entry index.</param>
    /// <returns>A read-only UTF-8 byte span.</returns>
    public ReadOnlySpan<byte> GetRawSpan(int index) =>
        _blob.AsSpan(_offsets[index], _offsets[index + 1] - _offsets[index]);

    /// <summary>
    /// Decodes entry <paramref name="index"/> as a managed <see cref="string"/>.
    /// </summary>
    /// <param name="index">Zero-based entry index.</param>
    /// <returns>The decoded UTF-8 string.</returns>
    public string GetString(int index) =>
        Encoding.UTF8.GetString(GetRawSpan(index));

    /// <summary>
    /// Finds the exact index of <paramref name="needle"/> in UTF-8 byte order, or <c>-1</c> if absent.
    /// </summary>
    /// <param name="needle">Target lookup string.</param>
    /// <returns>Matching zero-based index, or <c>-1</c>.</returns>
    public int FindExact(string needle)
    {
        if (string.IsNullOrEmpty(needle) || Count == 0)
        {
            return -1;
        }

        Span<byte> stackBuf = needle.Length <= 128 ? stackalloc byte[384] : new byte[Encoding.UTF8.GetMaxByteCount(needle.Length)];
        int written = Encoding.UTF8.GetBytes(needle.AsSpan(), stackBuf);
        return FindExactUtf8(stackBuf[..written]);
    }

    /// <summary>
    /// Finds the exact index of <paramref name="needleUtf8"/> in UTF-8 byte order, or <c>-1</c> if absent.
    /// </summary>
    /// <param name="needleUtf8">Target UTF-8 bytes.</param>
    /// <returns>Matching zero-based index, or <c>-1</c>.</returns>
    public int FindExactUtf8(ReadOnlySpan<byte> needleUtf8)
    {
        int lo = 0;
        int hi = Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int cmp = GetRawSpan(mid).SequenceCompareTo(needleUtf8);
            if (cmp < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo < Count && GetRawSpan(lo).SequenceEqual(needleUtf8) ? lo : -1;
    }
}
