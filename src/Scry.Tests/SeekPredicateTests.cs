using Microsoft.EntityFrameworkCore;

/// <summary>
/// The predicate a cursor resumes by, over rows sorted here, for both of the places a database can put
/// null. SQL Server puts it first and is walked in <see cref="PageWalkTests"/>; one that puts it last is
/// not a server every machine has, and the predicate for it is checked against such an order all the same.
/// </summary>
public class SeekPredicateTests
{
    public static IEnumerable<string> Orderings()
    {
        foreach (var key in PagingModel.NullableKeys)
        {
            yield return key;
            yield return $"-{key}";
        }

        yield return "Rank,-Label";
        yield return "-Rank,Label,Flag";
        yield return "Level,-Token";
        yield return "Nothing,-Rank";
        yield return "Shelf,-At";
    }

    [Test]
    [MethodDataSource(nameof(Orderings))]
    public async Task TakesEveryRowPastTheCursorAndNoOther(string ordering)
    {
        var rows = PagingModel.Loose().Cast<object>().ToList();
        var type = PagingModel.Row("Loose");
        foreach (var nulls in Enum.GetValues<ScryNullOrder>())
        {
            var keys = Keys(type, ordering, nulls);
            var sorted = rows.Order(Comparer<object>.Create((left, right) => Compare(left, right, keys, nulls))).ToList();
            for (var i = 0; i < sorted.Count; i++)
            {
                var because = $"nulls {nulls}, from row {i}";
                await Assert.That(Past(rows, sorted[i], type, keys, back: false)).IsEquivalentTo(sorted[(i + 1)..]).Because($"{because}, forward");
                await Assert.That(Past(rows, sorted[i], type, keys, back: true)).IsEquivalentTo(sorted[..i]).Because($"{because}, back");
            }
        }
    }

    // A provider nobody has looked up is not guessed at: a predicate for the wrong order ends a list early.
    [Test]
    public async Task ADatabaseThatIsNotKnownIsNotGuessed()
    {
        using (Assert.Multiple())
        {
            await Assert.That(NullPlacement.ForProvider("Microsoft.EntityFrameworkCore.SqlServer")).IsEqualTo(ScryNullOrder.First);
            await Assert.That(NullPlacement.ForProvider("Npgsql.EntityFrameworkCore.PostgreSQL")).IsEqualTo(ScryNullOrder.Last);
            await Assert.That(NullPlacement.ForProvider("Somebody.EntityFrameworkCore.Something")).IsNull();
            await Assert.That(NullPlacement.ForProvider(null)).IsNull();
        }
    }

    // CockroachDB is reached through PostgreSQL's provider and sorts null the other way round. What a host
    // says is of its database: rows supplied in memory are ordered here, and by .NET.
    [Test]
    public async Task WhatTheHostSaysOfItsDatabaseIsTaken()
    {
        await using var model = PagingModel.Unopened();
        await using var context = model.Open(_ => _.UseNpgsql("Host=unused"));
        var options = new ScryOptions(context.GetType());

        await Assert.That(NullPlacement.For(Scry.SourceKind.Entity, context, options)).IsEqualTo(ScryNullOrder.Last);

        // begin-snippet: serverNullOrder
        options.NullOrder = ScryNullOrder.First;
        // end-snippet

        await Assert.That(NullPlacement.For(Scry.SourceKind.Entity, context, options)).IsEqualTo(ScryNullOrder.First);

        options.NullOrder = ScryNullOrder.Last;
        await Assert.That(NullPlacement.For(Scry.SourceKind.Poco, context, options)).IsEqualTo(ScryNullOrder.First);
    }
    static List<object> Past(List<object> rows, object cursor, Type type, List<SeekKey> keys, bool back)
    {
        var values = keys
            .Select(_ => CursorCodec.TagValue(Value(cursor, _)))
            .Select(_ => new ConstNode(_.Value, _.Tag))
            .ToList();
        var predicate = PagingModel.Builder().BuildSeekPredicate(keys, values, type, back).Compile(preferInterpretation: true);
        return [.. rows.Where(_ => (bool) predicate.DynamicInvoke(_)!)];
    }

    // As the executor plans them: the keys asked for, those that may be null saying where nulls sort,
    // and the row's own key to part the rest.
    static List<SeekKey> Keys(Type type, string ordering, ScryNullOrder nulls)
    {
        List<SeekKey> keys = [];
        foreach (var key in ordering.Split(','))
        {
            var name = key.TrimStart('-');
            var nullable = name != "Shelf";
            keys.Add(new(new MemberNode([name]), key.StartsWith('-'), nullable ? nulls : null));
        }

        keys.Add(new(new MemberNode(["Id"]), Descending: false));
        return keys;
    }

    static int Compare(object left, object right, List<SeekKey> keys, ScryNullOrder nulls)
    {
        foreach (var key in keys)
        {
            var compared = Compare(Value(left, key), Value(right, key), nulls);
            if (compared != 0)
            {
                return key.Descending ? -compared : compared;
            }
        }

        return 0;
    }

    static int Compare(object? left, object? right, ScryNullOrder nulls)
    {
        if (left is null || right is null)
        {
            var compared = (left is null ? 0 : 1) - (right is null ? 0 : 1);
            return nulls == ScryNullOrder.First ? compared : -compared;
        }

        if (left is string text)
        {
            return string.CompareOrdinal(text, (string) right);
        }

        return ((IComparable) left).CompareTo(right);
    }

    static object? Value(object row, SeekKey key) =>
        row.GetType().GetProperty(((MemberNode) key.Key).Path[0])!.GetValue(row);
}
