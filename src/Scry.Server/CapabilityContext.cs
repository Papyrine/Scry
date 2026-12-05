/// <summary>
/// Decides a query's capability and refusal members for one call: whether the caller may send each
/// command at all, the row expression a targeted command's policy answers with, and the reasons it
/// gives — and the same for each capability not tied to a command. Each policy is asked once per call,
/// however many times — or rows — the query reads its capability or its refusal.
/// </summary>
/// <remarks>
/// A live query is one call per run, so what a capability reads is decided again on every run: a row
/// policy's condition is re-evaluated in the database, and a command-wide decision that reads a claim
/// reaches the screen as soon as the next run asks.
/// </remarks>
sealed class CapabilityContext(Schema schema, ScryPolicyContext context, string defaultRefusal)
{
    Dictionary<string, Decision> decided = new(StringComparer.Ordinal);

    // What the host's read-only policy said, once asked: one answer for every command this call reads.
    (bool Asked, string? Reason) readOnly;

    /// <summary>
    /// The value of <paramref name="member"/> for the row <paramref name="owner"/>. A capability: false
    /// where the caller may not send the command at all, the policy's row condition read against the row
    /// where it has one, and true otherwise. A refusal: null exactly where the capability is true, and
    /// otherwise the policy's reason, or <see cref="ScryOptions.DefaultRefusal"/> where it gave none.
    /// A reason that shows a value of the row reads it through <paramref name="read"/>.
    /// </summary>
    public Expression Evaluate(Member member, Expression owner, Func<Expression, PropertyInfo, Expression> read)
    {
        var decision = Decide(member.Command!);
        if (member.IsRefusal)
        {
            return Refusal(decision, owner, read);
        }

        if (decision.Rows is not { } rows)
        {
            return Fixed(decision.Allowed);
        }

        return Inline(rows, owner);
    }

    Expression Refusal(Decision decision, Expression owner, Func<Expression, PropertyInfo, Expression> read)
    {
        if (!decision.Allowed)
        {
            return Fixed(decision.Reason ?? defaultRefusal);
        }

        if (decision.Reasons is { } reasons)
        {
            return InlineReason(reasons, owner, read);
        }

        if (decision.Rows is { } rows)
        {
            return Expression.Condition(
                Inline(rows, owner),
                Fixed(null),
                Fixed(defaultRefusal));
        }

        return Fixed(null);
    }

    /// <summary>
    /// A command policy's row condition read against <paramref name="owner"/>, with every value it wrote
    /// in as a literal bound as a parameter instead: a policy spelling a caller's id into its expression
    /// would otherwise be a statement — and a cached plan — per caller.
    /// </summary>
    public static Expression Inline(LambdaExpression rows, Expression owner)
    {
        var body = new ParameterReplacer(rows.Parameters[0], owner).Visit(rows.Body);
        return ConstantParameterizer.Instance.Visit(body);
    }

    /// <summary>
    /// A policy's reasons read against <paramref name="owner"/>, as <see cref="Inline"/> reads a row
    /// condition — and, where a reason joins or lists anything, in the form the database reads it in:
    /// every value of the row it shows read through <paramref name="read"/>, as a query of that member
    /// would read it; every piece that may be null read as empty, as .NET joins it, where SQL would make
    /// the whole join null; and every list written out item by item. See <see cref="RefusalReasons"/>.
    /// </summary>
    public static Expression InlineReason(LambdaExpression reasons, Expression owner, Func<Expression, PropertyInfo, Expression> read)
    {
        if (!RefusalReasons.Composed(reasons.Body))
        {
            return Inline(reasons, owner);
        }

        var body = new ReasonInliner(reasons.Parameters[0], owner, read).Reason(reasons.Body);
        return ConstantParameterizer.Instance.Visit(body);
    }

    /// <summary>
    /// A capability that is the same for every row, bound as a parameter the way a client's constant is.
    /// A bare constant would do in a filter, but a projection whose leaves are all constants is one the
    /// provider evaluates on the client whole — and refuses, as a constant it would have to hold.
    /// </summary>
    public static Expression Fixed(bool value) =>
        Parameterization.Parameterize(value, typeof(bool));

    /// <summary>A refusal that is the same for every row, bound as a parameter as <see cref="Fixed(bool)"/> is.</summary>
    public static Expression Fixed(string? value) =>
        Parameterization.Parameterize(value!, typeof(string));

    Decision Decide(string name)
    {
        if (decided.TryGetValue(name, out var decision))
        {
            return decision;
        }

        // A capability and a command share one set of names, so a name is one or the other.
        if (schema.TryGetCapability(name, out var capability))
        {
            decision = Decide(capability);
        }
        else
        {
            schema.TryGetCommand(name, out var command);
            decision = Decide(command);
        }

        decided[name] = decision;
        return decision;
    }

    // A capability not tied to a command has no commands switch to be off with: its policy is all there
    // is, and it always has one.
    Decision Decide(CapabilityMeta capability)
    {
        var caller = CapabilityPolicy.Caller(capability.Policy, capability.ClrType, context);
        if (!caller.Allowed)
        {
            return new(false, caller.Reason, null, null);
        }

        var rows = CapabilityPolicy.RowsAndReasons(capability.Policy, capability.ClrType, context);
        return new(true, null, rows?.Rows, rows?.Reasons);
    }

    Decision Decide(CommandMeta? command)
    {
        if (command is not {Available: true})
        {
            return new(false, null, null, null);
        }

        // A server that takes no commands right now refuses every caller alike, before any policy is
        // asked about who they are.
        if (command.ReadOnly is { } gate &&
            ReadOnly(gate) is { } reason)
        {
            return new(false, reason, null, null);
        }

        if (command.Policy is not { } policy)
        {
            return new(true, null, null, null);
        }

        var caller = CommandPolicy.Caller(policy, command.ClrType, context);
        if (!caller.Allowed)
        {
            return new(false, caller.Reason, null, null);
        }

        var rows = CommandPolicy.RowsAndReasons(policy, command.ClrType, context);
        return new(true, null, rows?.Rows, rows?.Reasons);
    }

    string? ReadOnly(Type gate)
    {
        if (!readOnly.Asked)
        {
            readOnly = (true, ReadOnlyPolicy.Reason(gate, context));
        }

        return readOnly.Reason;
    }

    readonly record struct Decision(bool Allowed, string? Reason, LambdaExpression? Rows, LambdaExpression? Reasons);

    sealed class ParameterReplacer(ParameterExpression parameter, Expression replacement) :
        ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == parameter)
            {
                return replacement;
            }

            return node;
        }
    }

    /// <summary>
    /// Rewrites a reason's own positions — what it can answer with, never a test choosing between them,
    /// which reads the row as a row condition does — into the form the database reads.
    /// </summary>
    sealed class ReasonInliner(ParameterExpression row, Expression owner, Func<Expression, PropertyInfo, Expression> read)
    {
        ParameterReplacer replacer = new(row, owner);

        static Expression empty = Expression.Constant("");

        public Expression Reason(Expression reason)
        {
            if (reason is ConditionalExpression conditional)
            {
                return Expression.Condition(
                    Raw(conditional.Test),
                    Reason(conditional.IfTrue),
                    Reason(conditional.IfFalse),
                    conditional.Type);
            }

            if (reason is MethodCallExpression call &&
                RefusalReasons.IsList(call))
            {
                return List(call);
            }

            if (RefusalReasons.Joined(reason) is { } pieces)
            {
                return RefusalReasons.Join(pieces.Select(Piece));
            }

            return Raw(reason);
        }

        Expression Raw(Expression expression) =>
            replacer.Visit(expression);

        // A piece of a join: a value of the row read as a query reads it, and anything that may be null
        // read as empty. A literal and a join are never null, and are left as they are.
        Expression Piece(Expression piece)
        {
            if (RefusalReasons.OwnMember(piece, row) is { } member)
            {
                return Empty(read(owner, member));
            }

            var rewritten = Reason(piece);
            if (piece is ConstantExpression {Value: not null} ||
                RefusalReasons.Joined(piece) is not null)
            {
                return rewritten;
            }

            return Empty(rewritten);
        }

        // Each item present where it answers anything, decided as the list's absence is — from what
        // chooses between reasons, never from a value one would show — and joined to those before it
        // by the separator only where one of them was present too. Null where none is.
        Expression List(MethodCallExpression call)
        {
            var prefix = Fixed(call.Arguments[0]);
            var separator = Fixed(call.Arguments[1]);
            Expression? before = null;
            Expression? joined = null;
            foreach (var item in ((NewArrayExpression) call.Arguments[2]).Expressions)
            {
                var present = Expression.Not(Raw(RefusalReasons.Absent(item)));
                var value = Reason(item);
                var piece = value;
                if (before is not null)
                {
                    piece = RefusalReasons.Join([Expression.Condition(before, separator, empty), value]);
                }

                var contribution = Expression.Condition(present, piece, empty);
                joined = joined is null ? contribution : RefusalReasons.Join([joined, contribution]);
                before = before is null ? present : Expression.OrElse(before, present);
            }

            if (before is null)
            {
                return Expression.Constant(null, typeof(string));
            }

            return Expression.Condition(
                before,
                RefusalReasons.Join([prefix, joined!]),
                Expression.Constant(null, typeof(string)));
        }

        Expression Fixed(Expression expression)
        {
            var value = Raw(expression);
            if (expression is ConstantExpression {Value: not null})
            {
                return value;
            }

            return Empty(value);
        }

        static Expression Empty(Expression value) =>
            Expression.Coalesce(value, empty);
    }

    /// <summary>
    /// Rewrites every non-null scalar literal as the member read off a captured object that a closure
    /// would have produced, which the provider binds as a parameter. See <see cref="Parameterization"/>.
    /// </summary>
    sealed class ConstantParameterizer :
        ExpressionVisitor
    {
        public static ConstantParameterizer Instance { get; } = new();

        protected override Expression VisitConstant(ConstantExpression node)
        {
            if (node.Value is null ||
                !Schema.IsScalar(node.Type))
            {
                return node;
            }

            return Parameterization.Parameterize(node.Value, node.Type);
        }
    }
}
