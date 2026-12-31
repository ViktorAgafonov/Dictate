using System.Text;

namespace Dictate.Asr;

/// <summary>
/// CTC greedy decode for character-level vocabularies (GigaAM-v4): drop the blank
/// label, merge consecutive repeats, map the remaining ids to single characters.
/// Mirrors gigaam.decoding.CTCGreedyDecoding for its plain-list tokenizer; the
/// blank id is one past the last vocabulary entry (145 for the 146-class e2e head).
/// </summary>
public sealed class CharCtcDecoder
{
    private readonly string[] _vocabulary;

    public CharCtcDecoder(IReadOnlyList<string> vocabulary)
    {
        ArgumentNullException.ThrowIfNull(vocabulary);
        if (vocabulary.Count == 0)
            throw new ArgumentException("vocabulary must not be empty", nameof(vocabulary));
        _vocabulary = vocabulary.ToArray();
        BlankId = _vocabulary.Length;
    }

    /// <summary>The blank label id: one past the last vocabulary entry.</summary>
    public int BlankId { get; }

    public IReadOnlyList<string> Vocabulary => _vocabulary;

    /// <summary>Returns the decoded text and the number of emitted characters.</summary>
    public (string Text, int TokenCount) Decode(ReadOnlySpan<long> labels)
    {
        var sb = new StringBuilder();
        long previous = BlankId;
        int tokens = 0;
        foreach (long label in labels)
        {
            if (label != BlankId && label != previous)
            {
                if ((ulong)label >= (ulong)_vocabulary.Length)
                    throw new InvalidDataException(
                        $"CTC label {label} is outside the vocabulary (0..{_vocabulary.Length - 1}).");
                sb.Append(_vocabulary[(int)label]);
                tokens++;
            }
            previous = label;
        }
        return (sb.ToString(), tokens);
    }
}