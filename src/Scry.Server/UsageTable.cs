/// <summary>
/// What each known client version has sent, in this process's memory: what
/// <see cref="ScryMemoryUsageStore"/> keeps, and where entries gather on their way to any other store.
/// </summary>
/// <remarks>
/// A client is known by its stamp, and a stamp nobody has told this about is refused. So what a caller
/// can make it hold is bounded by the versions served and the limits on each, whatever stamps are sent.
/// </remarks>
sealed class UsageTable
{
    Lock gate = new();
    Dictionary<string, Client> clients = new(StringComparer.Ordinal);

    /// <summary>
    /// Makes a stamp known, and returns every stamp that is, with its label. One already known stays as
    /// it is.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Know(string stamp, ScryIntrospection? description, string? release)
    {
        lock (gate)
        {
            clients.TryAdd(stamp, new(description, release));
            return clients.ToDictionary(_ => _.Key, _ => _.Value.Release, StringComparer.Ordinal);
        }
    }

    /// <summary>Makes each of these stamps known, by the label a store has it under.</summary>
    public void Know(IReadOnlyDictionary<string, string?> releases)
    {
        lock (gate)
        {
            foreach (var (stamp, release) in releases)
            {
                if (clients.TryGetValue(stamp, out var client))
                {
                    client.Release = release;
                    continue;
                }

                clients.Add(stamp, new(null, release));
            }
        }
    }

    /// <summary>What a stamp is called: its label, or itself where it has none. Null where it is not known.</summary>
    public string? NameOf(string stamp)
    {
        lock (gate)
        {
            if (clients.TryGetValue(stamp, out var client))
            {
                return client.Release ?? stamp;
            }

            return null;
        }
    }

    /// <summary>One client version as several files have it, with everything that any of them says it sent.</summary>
    public static ScryUsageClient Together(IReadOnlyList<ScryUsageClient> parts)
    {
        var first = parts[0];
        if (parts.Count == 1)
        {
            return first;
        }

        // Each file was held to the limits of what recorded it, and to no others.
        var limits = new ScryUsageLimits(int.MaxValue, int.MaxValue, int.MaxValue, KeepFrom: null);
        var table = new UsageTable();
        table.Know(first.Stamp, first.Description, first.Release);
        table.Merge(
            [
                .. parts.Select(_ => new ScryUsageEntries(_.Stamp, _.Shapes)
                {
                    Incomplete = _.Incomplete
                })
            ],
            limits);
        return table.Read().Clients.Single();
    }

    /// <summary>Adds one request. Does nothing where its stamp is not known.</summary>
    public void Add(string stamp, UsageForm form, ScryUsageSeen seen, ScryUsageLimits limits, int maxEntry)
    {
        // What is too long to keep is left out before it is added to anything: a shape with everything
        // it was sent with, a condition by itself.
        var incomplete = false;
        List<ScryUsageCondition> conditions = [];
        foreach (var condition in form.Conditions)
        {
            if (condition.Length > maxEntry)
            {
                incomplete = true;
                continue;
            }

            conditions.Add(new(condition, seen));
        }

        lock (gate)
        {
            if (!clients.TryGetValue(stamp, out var client))
            {
                return;
            }

            if (form.Shape.Length > maxEntry)
            {
                client.Incomplete = true;
                return;
            }

            client.Incomplete |= incomplete;
            client.Merge(
                new(form.Kind, form.Shape, seen)
                {
                    Rows = form.Rows,
                    InValues = form.InValues,
                    Nodes = form.Nodes,
                    Conditions = conditions
                },
                limits);
        }
    }

    /// <summary>Adds what was gathered elsewhere, and forgets what is too old to keep.</summary>
    public void Merge(IReadOnlyList<ScryUsageEntries> entries, ScryUsageLimits limits)
    {
        lock (gate)
        {
            foreach (var entry in entries)
            {
                if (!clients.TryGetValue(entry.Stamp, out var client))
                {
                    continue;
                }

                client.Incomplete |= entry.Incomplete;
                foreach (var shape in entry.Shapes)
                {
                    client.Merge(shape, limits);
                }
            }

            if (limits.KeepFrom is { } from)
            {
                foreach (var client in clients.Values)
                {
                    client.Forget(from);
                }
            }
        }
    }

    /// <summary>Everything gathered since this was last asked, which is then no longer held.</summary>
    public List<ScryUsageEntries> Drain()
    {
        lock (gate)
        {
            List<ScryUsageEntries> drained = [];
            foreach (var (stamp, client) in clients)
            {
                if (client.Shapes.Count == 0 &&
                    !client.Incomplete)
                {
                    continue;
                }

                drained.Add(
                    new(stamp, client.Read())
                    {
                        Incomplete = client.Incomplete
                    });
                client.Clear();
            }

            return drained;
        }
    }

    /// <summary>Every client whose description is held, with what it has sent.</summary>
    public ScryClientUsage Read()
    {
        lock (gate)
        {
            return new(
            [
                .. clients.Values
                    .Where(_ => _.Description is not null)
                    .Select(_ => new ScryUsageClient(_.Description!, _.Read())
                    {
                        Release = _.Release,
                        Incomplete = _.Incomplete
                    })
            ]);
        }
    }

    sealed class Client(ScryIntrospection? description, string? release)
    {
        int size;

        public ScryIntrospection? Description => description;

        public string? Release { get; set; } = release;

        public bool Incomplete { get; set; }

        public Dictionary<(ScryUsageKind Kind, string Shape), Entry> Shapes { get; } = [];

        public void Merge(ScryUsageShape shape, ScryUsageLimits limits)
        {
            var key = (shape.Kind, shape.Shape);
            if (!Shapes.TryGetValue(key, out var entry))
            {
                if (Shapes.Count >= limits.Shapes ||
                    !Reserve(shape.Shape, limits))
                {
                    Incomplete = true;
                    return;
                }

                Shapes[key] = entry = new()
                {
                    Seen = shape.Seen
                };
            }
            else
            {
                entry.Seen = entry.Seen.And(shape.Seen);
            }

            entry.Rows = Math.Max(entry.Rows, shape.Rows);
            entry.InValues = Math.Max(entry.InValues, shape.InValues);
            entry.Nodes = Math.Max(entry.Nodes, shape.Nodes);

            foreach (var condition in shape.Conditions)
            {
                if (entry.Conditions.TryGetValue(condition.Condition, out var seen))
                {
                    entry.Conditions[condition.Condition] = seen.And(condition.Seen);
                    continue;
                }

                if (entry.Conditions.Count >= limits.Conditions ||
                    !Reserve(condition.Condition, limits))
                {
                    Incomplete = true;
                    continue;
                }

                entry.Conditions[condition.Condition] = condition.Seen;
            }
        }

        bool Reserve([Json] string added, ScryUsageLimits limits)
        {
            if (size + added.Length > limits.Size)
            {
                return false;
            }

            size += added.Length;
            return true;
        }

        public void Forget(Date from)
        {
            foreach (var (key, entry) in Shapes)
            {
                // A shape is seen whenever one of its conditions is, so an old one takes them with it.
                if (!entry.Seen.Since(from))
                {
                    size -= key.Shape.Length + entry.Conditions.Keys.Sum(_ => _.Length);
                    Shapes.Remove(key);
                    continue;
                }

                foreach (var (condition, seen) in entry.Conditions)
                {
                    if (!seen.Since(from))
                    {
                        size -= condition.Length;
                        entry.Conditions.Remove(condition);
                    }
                }
            }
        }

        public void Clear()
        {
            Shapes.Clear();
            Incomplete = false;
            size = 0;
        }

        public List<ScryUsageShape> Read() =>
        [
            .. Shapes.Select(_ => new ScryUsageShape(_.Key.Kind, _.Key.Shape, _.Value.Seen)
            {
                Rows = _.Value.Rows,
                InValues = _.Value.InValues,
                Nodes = _.Value.Nodes,
                Conditions = [.. _.Value.Conditions.Select(condition => new ScryUsageCondition(condition.Key, condition.Value))]
            })
        ];
    }

    sealed class Entry
    {
        public ScryUsageSeen Seen { get; set; }

        public int Rows { get; set; }

        public int InValues { get; set; }

        public int Nodes { get; set; }

        public Dictionary<string, ScryUsageSeen> Conditions { get; } = new(StringComparer.Ordinal);
    }
}
