/// <summary>
/// Reads the property a FluentValidation failure names into the two things a command error carries:
/// the payload member, and for one element of a list its index.
/// </summary>
static class FluentPropertyName
{
    /// <summary>
    /// <c>Name</c> is a member, <c>Items[2]</c> a member and an index, and nothing at all is a failure
    /// about the command as a whole. A longer path, <c>Items[2].Text</c>, is read as far as a payload
    /// goes: a command carries values and lists of values, so the member and the element are all there
    /// is to name.
    /// </summary>
    public static (string? Member, int? Index) Read(string? property)
    {
        if (string.IsNullOrEmpty(property))
        {
            return (null, null);
        }

        var end = 0;
        while (end < property.Length &&
               property[end] != '[' &&
               property[end] != '.')
        {
            end++;
        }

        var member = property[..end];
        if (member.Length == 0)
        {
            return (null, null);
        }

        if (end == property.Length ||
            property[end] != '[')
        {
            return (member, null);
        }

        var close = property.IndexOf(']', end);
        if (close > end + 1 &&
            int.TryParse(property.AsSpan(end + 1, close - end - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return (member, index);
        }

        return (member, null);
    }
}
