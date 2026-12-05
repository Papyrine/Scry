/// <summary>
/// The rules a row reason expression is held to, and the forms it is read in. Every reason it can
/// answer with is made of string literals and values the policy worked out before writing the
/// expression, chosen between with <c>?:</c>, joined with <c>+</c>, or listed with
/// <see cref="ScryReasons.List"/>; and, as a piece of a joined reason, a string member of the row the
/// reason is about.
/// </summary>
/// <remarks>
/// <para>
/// What chooses between the reasons is free to read the row, as a row condition is. It decides only
/// which text is shown, and fixed text says no more than which conditions held.
/// </para>
/// <para>
/// A value read off the row is shown, so it is not read as the policy wrote it, through no rule at
/// all, but as a query of that member would read it: allow-listed, under its mask, and told to the
/// disclosure audit (<see cref="CapabilityContext.InlineReason"/>). Only the row's own members, since a
/// reason is shown only on a row the caller can read, and a navigation would reach rows it may not.
/// And only as a piece of a join, which is never null, so whether a row is refused never turns on a
/// value a mask may hide.
/// </para>
/// </remarks>
static class RefusalReasons
{
    static MethodInfo concat = typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!;
    static MethodInfo list = typeof(ScryReasons).GetMethod(nameof(ScryReasons.List))!;

    const string Rule = "Every reason is a string literal or a value the policy worked out before writing the expression, chosen between with ?:, joined with +, or listed with ScryReasons.List; a string member of the row is read only as a piece of a joined reason — `_ => _.Shipped ? \"'\" + _.Name + \"' has shipped\" : null`.";

    /// <summary>
    /// The rows <paramref name="reasons"/> allows — those it answers null for — and the reasons with what
    /// they read off the row to show. Throws where a reason it can answer with breaks the rules.
    /// </summary>
    public static RowDecision Decide(LambdaExpression reasons, Type policy, Type subject, string kind = "Command")
    {
        var reads = new List<PropertyInfo>();
        if (Problem(reasons.Body, reasons.Parameters[0], reads) is { } problem)
        {
            throw new($"{kind} policy '{policy.Name}' answers RefuseRow for '{subject.Name}' with a reason {problem}. {Rule}");
        }

        return new(Expression.Lambda(Absent(reasons.Body), reasons.Parameters), reasons)
        {
            Reads = reads
        };
    }

    // What is wrong with a reason, or null where nothing is.
    static string? Problem(Expression reason, ParameterExpression row, List<PropertyInfo> reads)
    {
        while (reason is ConditionalExpression conditional)
        {
            if (Problem(conditional.IfTrue, row, reads) is { } branchProblem)
            {
                return branchProblem;
            }

            reason = conditional.IfFalse;
        }

        if (reason is MethodCallExpression call &&
            IsList(call))
        {
            if ((FixedProblem(call.Arguments[0], row) ?? FixedProblem(call.Arguments[1], row)) is { } fixedProblem)
            {
                return fixedProblem;
            }

            if (call.Arguments[2] is not NewArrayExpression {NodeType: ExpressionType.NewArrayInit} items)
            {
                return "that lists items made before the expression: ScryReasons.List is handed each item in the call, so each can be read in the database";
            }

            foreach (var item in items.Expressions)
            {
                if (Problem(item, row, reads) is { } itemProblem)
                {
                    return itemProblem;
                }
            }

            return null;
        }

        if (Joined(reason) is { } pieces)
        {
            foreach (var piece in pieces)
            {
                if (PieceProblem(piece, row, reads) is { } pieceProblem)
                {
                    return pieceProblem;
                }
            }

            return null;
        }

        if (OwnMember(reason, row) is { } member)
        {
            return $"that is '{member.Name}' read straight off the row: a member of the row is read only as a piece of a joined reason, which is never null, so its value cannot decide whether the row is refused";
        }

        if (JoinedOtherwise(reason, row) is { } other)
        {
            return NotString(other);
        }

        return FixedProblem(reason, row);
    }

    static string NotString(PropertyInfo member) =>
        $"that joins '{member.Name}', a {member.PropertyType.Name}: a reason joins only string members of the row, since the database would not write another value as .NET does";

    // A member of the row joined through string.Concat's object overloads, which is how C# joins a
    // string to anything that is not one.
    static PropertyInfo? JoinedOtherwise(Expression expression, ParameterExpression row)
    {
        IReadOnlyList<Expression> operands;
        if (expression is BinaryExpression {NodeType: ExpressionType.Add, Method: { } method} add &&
            method.DeclaringType == typeof(string))
        {
            operands = [add.Left, add.Right];
        }
        else if (expression is MethodCallExpression call &&
                 call.Method.DeclaringType == typeof(string) &&
                 call.Method.Name == nameof(string.Concat))
        {
            operands = call.Arguments;
        }
        else
        {
            return null;
        }

        foreach (var operand in operands)
        {
            var inner = operand;
            if (operand is UnaryExpression {NodeType: ExpressionType.Convert} convert)
            {
                inner = convert.Operand;
            }

            if (OwnMember(inner, row) is {PropertyType: var type} member &&
                type != typeof(string))
            {
                return member;
            }

            if (JoinedOtherwise(inner, row) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    static string? PieceProblem(Expression piece, ParameterExpression row, List<PropertyInfo> reads)
    {
        if (OwnMember(piece, row) is { } member)
        {
            if (member.PropertyType != typeof(string))
            {
                return NotString(member);
            }

            reads.Add(member);
            return null;
        }

        return Problem(piece, row, reads);
    }

    static string? FixedProblem(Expression expression, ParameterExpression row)
    {
        if (Fixed(expression))
        {
            return null;
        }

        if (Path(expression, row) is { } path)
        {
            return $"that reads '{path}' through a navigation: a reason reads only the row's own members, since a navigation reaches rows the caller may not see";
        }

        return "built from what the query reads";
    }

    // A literal, or a value the policy worked out before the expression existed.
    static bool Fixed(Expression expression) =>
        expression switch
        {
            ConditionalExpression conditional => Fixed(conditional.IfTrue) && Fixed(conditional.IfFalse),
            ConstantExpression => true,
            DefaultExpression => true,
            UnaryExpression {NodeType: ExpressionType.Convert} convert => Fixed(convert.Operand),
            // A captured local: a field read off the closure the compiler made, worked out before the
            // expression existed.
            MemberExpression {Expression: null or ConstantExpression or MemberExpression} member => Captured(member),
            _ => false
        };

    static bool Captured(MemberExpression member) =>
        member.Expression switch
        {
            null or ConstantExpression => true,
            MemberExpression inner => Captured(inner),
            _ => false
        };

    /// <summary>A property read straight off the row, or null for anything else.</summary>
    public static PropertyInfo? OwnMember(Expression expression, ParameterExpression row)
    {
        if (expression is MemberExpression {Member: PropertyInfo property} member &&
            member.Expression == row)
        {
            return property;
        }

        return null;
    }

    // A member path that starts at the row and passes another member on the way: a navigation.
    static string? Path(Expression expression, ParameterExpression row)
    {
        var names = new List<string>();
        var current = expression;
        while (current is MemberExpression member)
        {
            names.Add(member.Member.Name);
            current = member.Expression;
        }

        if (current != row ||
            names.Count < 2)
        {
            return null;
        }

        names.Reverse();
        return string.Join('.', names);
    }

    /// <summary>Whether a call is <see cref="ScryReasons.List"/>.</summary>
    public static bool IsList(MethodCallExpression call) =>
        call.Method == list;

    /// <summary>
    /// The pieces of a joined reason, in order, or null where <paramref name="expression"/> is not one:
    /// a <c>+</c> of two strings, or <see cref="string.Concat(string, string)"/> and its longer forms.
    /// A join of a join is one join.
    /// </summary>
    public static List<Expression>? Joined(Expression expression)
    {
        if (!IsJoin(expression))
        {
            return null;
        }

        var pieces = new List<Expression>();
        Flatten(expression, pieces);
        return pieces;
    }

    static void Flatten(Expression expression, List<Expression> pieces)
    {
        if (!IsJoin(expression))
        {
            pieces.Add(expression);
            return;
        }

        foreach (var piece in Operands(expression))
        {
            Flatten(piece, pieces);
        }
    }

    static bool IsJoin(Expression expression) =>
        expression switch
        {
            BinaryExpression {NodeType: ExpressionType.Add} add => add.Method == concat,
            MethodCallExpression call => IsConcat(call),
            _ => false
        };

    // string.Concat over strings alone: two to four of them, or an array of them written in the call.
    // The overloads taking objects would write a value as .NET does, which the database would not.
    static bool IsConcat(MethodCallExpression call)
    {
        if (call.Method.DeclaringType != typeof(string) ||
            call.Method.Name != nameof(string.Concat))
        {
            return false;
        }

        var parameters = call.Method.GetParameters();
        if (parameters is [{ } array] &&
            array.ParameterType == typeof(string[]))
        {
            return call.Arguments[0] is NewArrayExpression {NodeType: ExpressionType.NewArrayInit};
        }

        return parameters.Length >= 2 &&
               parameters.All(_ => _.ParameterType == typeof(string));
    }

    static IEnumerable<Expression> Operands(Expression join)
    {
        if (join is BinaryExpression add)
        {
            return [add.Left, add.Right];
        }

        var call = (MethodCallExpression) join;
        if (call.Arguments is [NewArrayExpression array])
        {
            return array.Expressions;
        }

        return call.Arguments;
    }

    /// <summary>Joins pieces the way the database reads a join: a <c>+</c> of two strings at a time.</summary>
    public static Expression Join(IEnumerable<Expression> pieces) =>
        pieces.Aggregate((left, right) => Expression.Add(left, right, concat));

    /// <summary>
    /// Where a reason answers null, read without anything it would show: a joined reason never does, a
    /// list does where every item does, a choice does where the branch it takes does, and a fixed value
    /// where it is null. A reason with no join and no list is read as it always was, compared with null
    /// whole.
    /// </summary>
    public static Expression Absent(Expression reason)
    {
        if (!Composed(reason))
        {
            return Expression.Equal(reason, Expression.Constant(null, typeof(string)));
        }

        if (reason is ConditionalExpression conditional)
        {
            var ifTrue = Absent(conditional.IfTrue);
            var ifFalse = Absent(conditional.IfFalse);
            if (Never(ifTrue) &&
                Never(ifFalse))
            {
                return ifTrue;
            }

            return Expression.Condition(conditional.Test, ifTrue, ifFalse);
        }

        if (reason is MethodCallExpression call &&
            IsList(call))
        {
            Expression? every = null;
            foreach (var item in ((NewArrayExpression) call.Arguments[2]).Expressions)
            {
                var absent = Absent(item);
                if (Never(absent))
                {
                    return absent;
                }

                every = every is null ? absent : Expression.AndAlso(every, absent);
            }

            return every ?? Expression.Constant(true);
        }

        return Expression.Constant(false);
    }

    static bool Never(Expression absent) =>
        absent is ConstantExpression {Value: false};

    /// <summary>Whether a reason joins or lists anything, anywhere it can answer from.</summary>
    public static bool Composed(Expression reason) =>
        reason switch
        {
            ConditionalExpression conditional => Composed(conditional.IfTrue) || Composed(conditional.IfFalse),
            MethodCallExpression call when IsList(call) => true,
            _ => IsJoin(reason)
        };
}
