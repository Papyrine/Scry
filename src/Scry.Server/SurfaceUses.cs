/// <summary>
/// What a request names of the allow-list, as <see cref="QueryValidator"/> finds it: each source, and
/// each member of each path, with the name it was asked for by.
/// </summary>
/// <remarks>
/// Filled by the validator and not by a walk of its own, because only the validator knows what type a
/// path is read off after a join, a group or a flatten.
/// </remarks>
sealed class SurfaceUses
{
    public List<(string Asked, ScrySource Source)> Sources { get; } = [];

    public List<MemberUse> Members { get; } = [];

    public void Source(string asked, ScrySource source) =>
        Sources.Add((asked, source));

    public void Member(IReadOnlyList<string> path, int index, TypeMeta type, Member member) =>
        Members.Add(new(path, index, type, member));
}

/// <summary>One member a request reads.</summary>
/// <param name="Path">The path it is part of: the very list the request holds, which is how one use of a member is told from another.</param>
/// <param name="Index">Where in the path it is.</param>
/// <param name="Type">The type it was found on.</param>
/// <param name="Member">The member, under its current name.</param>
readonly record struct MemberUse(IReadOnlyList<string> Path, int Index, TypeMeta Type, Member Member)
{
    public string Asked => Path[Index];

    public bool Last => Index == Path.Count - 1;
}
