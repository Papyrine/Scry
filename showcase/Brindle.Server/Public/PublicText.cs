using System.Text.RegularExpressions;

/// <summary>
/// What may not be written on a desk that anyone can reach. Off unless <c>Brindle:Public</c> is set:
/// a deployment where every visitor signs in as one of the same few people, and so reads what the
/// last visitor wrote.
/// </summary>
/// <remarks>
/// Two things are refused: a web address, which is what an advertiser comes to leave, and a word
/// from a short list. The list stops the careless and nobody determined, and is not what keeps the
/// desk fit to show: that is the data being put back every night. See docs/scenario-azure.md.
/// </remarks>
// begin-snippet: brindlePublicText
sealed partial class PublicText
{
    public const string Setting = "Brindle:Public";

    const string Shared = "Everyone who visits reads what is written here.";

    readonly HashSet<string> words;

    public PublicText(IConfiguration configuration)
    {
        On = configuration.GetValue(Setting, false);
        words = On ? ReadWords() : [];
    }

    /// <summary>Whether this desk is one anyone can reach.</summary>
    public bool On { get; }

    /// <summary>Why that text is not taken, or null where it is.</summary>
    public string? Refuse(string? text)
    {
        if (!On ||
            string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (Address().IsMatch(text))
        {
            return $"Leave web addresses out. {Shared}";
        }

        return Tokens(text).Any(Listed) ? $"Choose other words. {Shared}" : null;
    }
    // end-snippet

    bool Listed(string token)
    {
        if (words.Contains(token))
        {
            return true;
        }

        foreach (var ending in endings)
        {
            if (token.Length > ending.Length + 2 &&
                token.EndsWith(ending, StringComparison.Ordinal) &&
                words.Contains(token[..^ending.Length]))
            {
                return true;
            }
        }

        return false;
    }

    static readonly string[] endings = ["s", "es", "ed", "er", "ers", "ing", "in", "y"];

    // Each word as written, as written with a letter held down let go of, and the single letters
    // somebody spaced or dotted apart put back together.
    static IEnumerable<string> Tokens(string text)
    {
        var apart = new StringBuilder();
        foreach (Match match in Word().Matches(Plain(text)))
        {
            var written = match.Value;
            var letters = written.Count(char.IsAsciiLetterLower);
            if (written.Length == 1 &&
                letters == 1)
            {
                apart.Append(written);
                continue;
            }

            if (apart.Length > 1)
            {
                yield return apart.ToString();
            }

            apart.Clear();

            // A digit or a sign stands in for a letter only beside letters: 455 is an amount, and
            // the A55 is a road.
            var word = letters > 1 ? Lettered(written) : written;
            yield return word;
            if (Held().IsMatch(word))
            {
                yield return Held().Replace(word, "$1");
                yield return Held().Replace(word, "$1$1");
            }
        }

        if (apart.Length > 1)
        {
            yield return apart.ToString();
        }
    }

    // Lower case, with the accents off.
    static string Plain(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    // The digits and signs that stand in for letters, read as them.
    static string Lettered(string word) =>
        string.Create(
            word.Length,
            word,
            (span, from) =>
            {
                for (var i = 0; i < from.Length; i++)
                {
                    span[i] = from[i] switch
                    {
                        '0' => 'o',
                        '1' => 'i',
                        '3' => 'e',
                        '4' => 'a',
                        '5' => 's',
                        '7' => 't',
                        '@' => 'a',
                        '$' => 's',
                        var ch => ch
                    };
                }
            });

    static HashSet<string> ReadWords()
    {
        using var stream = typeof(PublicText).Assembly.GetManifestResourceStream("Brindle.Server.Public.words.txt")!;
        using var reader = new StreamReader(stream);
        var read = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var word = line.Trim();
            if (word.Length > 0 &&
                !word.StartsWith('#'))
            {
                read.Add(word);
            }
        }

        return read;
    }

    [GeneratedRegex(@"https?://|www\.|\b[a-z0-9-]+\.(com|net|org|io|ru|cn|info|biz|xyz)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Address();

    [GeneratedRegex("[a-z0-9@$]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"([a-z])\1{2,}")]
    private static partial Regex Held();
}

static class PublicTextRules
{
    /// <summary>Holds a field to what a public desk takes, and says against that field why not.</summary>
    public static void Presentable<T>(this IRuleBuilder<T, string> rule, PublicText text) =>
        rule.Custom(
            (value, context) =>
            {
                if (text.Refuse(value) is { } reason)
                {
                    context.AddFailure(reason);
                }
            });
}

/// <summary>A note on a public desk is one its next visitor reads.</summary>
sealed class AddNoteValidator :
    AbstractValidator<AddNote>
{
    public AddNoteValidator(PublicText text) =>
        RuleFor(_ => _.Text).Presentable(text);
}

/// <summary>So is why a claim was withdrawn.</summary>
sealed class WithdrawClaimValidator :
    AbstractValidator<WithdrawClaim>
{
    public WithdrawClaimValidator(PublicText text) =>
        RuleFor(_ => _.Reason).Presentable(text);
}

/// <summary>And why the desk is frozen, which is across the top of every page.</summary>
sealed class StartFreezeValidator :
    AbstractValidator<StartFreeze>
{
    public StartFreezeValidator(PublicText text) =>
        RuleFor(_ => _.Reason).Presentable(text);
}
