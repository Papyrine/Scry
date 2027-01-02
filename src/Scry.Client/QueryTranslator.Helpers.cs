// The small questions every other part asks: what a value is, where a member path runs, and how a
// closure expression becomes a constant.
sealed partial class QueryTranslator
{
    /// <summary>
    /// Whether a type is one of the values a query reads directly, rather than a row whose members it
    /// names. Mirrors the server's <c>Schema.IsScalar</c>: the two only have to agree about what makes
    /// the lambda parameter itself readable, and a disagreement costs a rejected request rather than
    /// anything worse.
    /// </summary>
    static bool IsValue(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsPrimitive ||
               underlying.IsEnum ||
               underlying == typeof(string) ||
               underlying == typeof(decimal) ||
               underlying == typeof(DateTime) ||
               underlying == typeof(Date) ||
               underlying == typeof(Time) ||
               underlying == typeof(DateTimeOffset) ||
               underlying == typeof(TimeSpan) ||
               underlying == typeof(Guid) ||
               underlying == typeof(byte[]) ||
               NodaTypes.Contains(underlying);
    }

    // Mirrors the server, which refuses every function over a NodaTime value: whether one runs depends
    // on the provider and on how the column is mapped, and a query's author can know neither.
    static NotSupportedException ComputesOnNodaTime(string operation, Type type) =>
        new($"'{operation}' over a NodaTime '{type.Name}' is not supported by Scry: a query compares, orders, groups and returns one as it is. Compare it with a range, as _.Day >= from && _.Day < to, or compute on the value after the query returns.");

    // An operand about to be read as text, which a database would spell its own way and not as NodaTime
    // does. A value from outside the row is the client's to spell, and is a constant by then.
    Node TranslateText(Expression expression, ParameterExpression root)
    {
        if (Boxed(expression) is var type &&
            NodaTypes.Contains(type) &&
            ReferencesParameter(expression, root))
        {
            throw ComputesOnNodaTime(nameof(ToString), type);
        }

        return TranslateExpr(expression, root);
    }

    // Whether the expression is an optional value, whose Value and HasValue members are carried as the
    // member itself and as a comparison against null.
    static bool IsOptional(Expression expression) =>
        Nullable.GetUnderlyingType(expression.Type) is not null;

    static bool IsTemporal(Type? type) =>
        type == typeof(DateTime) ||
        type == typeof(Date) ||
        type == typeof(DateTimeOffset) ||
        type == typeof(Time);

    // The types the server compares three ways: numbers, text, and dates. Mirrors the server's own
    // allow-list, so an unsupported target refuses at translation rather than as a rejected request.
    // Enums are excluded by hand: their type code reports the underlying number's.
    static bool IsThreeWayComparable(Type type) =>
        type == typeof(string) ||
        IsTemporal(type) ||
        (!type.IsEnum &&
         Type.GetTypeCode(type) is
             TypeCode.Byte or
             TypeCode.SByte or
             TypeCode.Int16 or
             TypeCode.UInt16 or
             TypeCode.Int32 or
             TypeCode.UInt32 or
             TypeCode.Int64 or
             TypeCode.UInt64 or
             TypeCode.Single or
             TypeCode.Double or
             TypeCode.Decimal);

    // The two operands of an Equals that means ==: the instance and its one argument, or the two
    // arguments of the static spelling. Any other shape is an overload the set does not carry.
    static (Expression Left, Expression Right)? EqualityOperands(MethodCallExpression call) =>
        call switch
        {
            {Object: { } instance, Arguments: [var argument]} => (instance, argument),
            {Object: null, Arguments: [var first, var second]} => (first, second),
            _ => null
        };

    // The type an operand of Equals has before it was boxed to reach the object overload, as an
    // optional's value: a boxed optional is its value or null, so int? and int are one type here.
    static Type Boxed(Expression operand)
    {
        if (operand is UnaryExpression
            {
                NodeType: ExpressionType.Convert,
                Operand: var inner
            } &&
            operand.Type == typeof(object))
        {
            operand = inner;
        }

        return Nullable.GetUnderlyingType(operand.Type) ?? operand.Type;
    }

    static bool IsRooted(MemberExpression member, ParameterExpression root)
    {
        Expression? current = member;
        while (current is MemberExpression inner)
        {
            current = inner.Expression;
        }

        return current == root;
    }

    static List<string> MemberPath(MemberExpression member)
    {
        var path = new List<string>();
        Expression? current = member;
        while (current is MemberExpression inner)
        {
            // A nullable's Value is the member it wraps, wherever in the path it sits — an optional
            // struct complex member is read through one — and is dropped for the reason the Value
            // case in TranslateExpr drops it at the leaf.
            if (inner.Member.Name != "Value" ||
                inner.Expression is not { } owner ||
                !IsOptional(owner))
            {
                path.Add(inner.Member.Name);
            }

            current = inner.Expression;
        }

        path.Reverse();
        return path;
    }

    static bool ReferencesParameter(Expression expression, ParameterExpression parameter) =>
        new ParameterFinder(parameter).Found(expression);

    static int IntArgument(Expression expression) =>
        (int)Convert.ChangeType(Evaluate(expression)!, typeof(int), CultureInfo.InvariantCulture);

    internal static object? Evaluate(Expression expression)
    {
        // Closure state reads nothing of any row. An expression that reaches a lambda parameter — the
        // row of an enclosing lambda read from a nested one, the index of an indexed Where — is not
        // that, and compiling it would fail with the expression compiler's own message about an
        // undefined variable rather than with what Scry cannot carry.
        if (UnboundParameter.In(expression) is { } parameter)
        {
            throw new NotSupportedException(
                $"'{parameter.Name}' is a lambda parameter this part of the query cannot read. A Scry query lambda reads its own row and closure state only: a nested query cannot read the row it is written inside, and an index parameter has no meaning in the database.");
        }

        // Read directly where the shape allows — see ClosureReader for which shapes those are and
        // why. Every other shape is compiled, which on the interpreter the browser runs is the cost
        // that reader exists to skip.
        if (ClosureReader.TryRead(expression, out var value))
        {
            return value;
        }

        try
        {
            return Expression.Lambda(expression).Compile().DynamicInvoke();
        }
        // What the closure threw is what the query wrote, and DynamicInvoke wraps it. Unwrapped here
        // as the reader unwraps it, so which shape a closure happened to be does not change the
        // exception a query raises.
        catch (TargetInvocationException exception)
            when (exception.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
    }

    static LambdaExpression Lambda(Expression expression) =>
        expression switch
        {
            UnaryExpression
            {
                Operand: LambdaExpression lambda
            } => lambda,
            LambdaExpression lambda => lambda,
            _ => throw new NotSupportedException("Expected a lambda expression.")
        };

    static BinaryOp MapBinary(ExpressionType type) =>
        type switch
        {
            ExpressionType.Equal => BinaryOp.Equal,
            ExpressionType.NotEqual => BinaryOp.NotEqual,
            ExpressionType.LessThan => BinaryOp.LessThan,
            ExpressionType.LessThanOrEqual => BinaryOp.LessThanOrEqual,
            ExpressionType.GreaterThan => BinaryOp.GreaterThan,
            ExpressionType.GreaterThanOrEqual => BinaryOp.GreaterThanOrEqual,
            ExpressionType.AndAlso => BinaryOp.AndAlso,
            ExpressionType.OrElse => BinaryOp.OrElse,
            ExpressionType.Add => BinaryOp.Add,
            ExpressionType.Subtract => BinaryOp.Subtract,
            ExpressionType.Multiply => BinaryOp.Multiply,
            ExpressionType.Divide => BinaryOp.Divide,
            ExpressionType.Modulo => BinaryOp.Modulo,
            ExpressionType.Coalesce => BinaryOp.Coalesce,
            _ => throw new NotSupportedException($"Binary operator '{type}' is not supported.")
        };

    static ConstNode ConstantOf(object? value)
    {
        var (text, tag) = ValueTag.Of(value);
        return new(text, tag);
    }

    static NotSupportedException Unsupported(Expression expression) =>
        new($"Expression '{expression.NodeType}' is not supported by Scry.");

    // The first parameter an expression reads that no lambda inside it declares: what makes it
    // something other than closure state.
    internal sealed class UnboundParameter :
        ExpressionVisitor
    {
        HashSet<ParameterExpression> bound = [];
        ParameterExpression? found;

        public static ParameterExpression? In(Expression expression)
        {
            var finder = new UnboundParameter();
            finder.Visit(expression);
            return finder.found;
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            foreach (var parameter in node.Parameters)
            {
                bound.Add(parameter);
            }

            var visited = base.VisitLambda(node);
            foreach (var parameter in node.Parameters)
            {
                bound.Remove(parameter);
            }

            return visited;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (!bound.Contains(node))
            {
                found ??= node;
            }

            return base.VisitParameter(node);
        }
    }

    sealed class ParameterFinder(ParameterExpression target) :
        ExpressionVisitor
    {
        bool found;

        public bool Found(Expression expression)
        {
            found = false;
            Visit(expression);
            return found;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == target)
            {
                found = true;
            }

            return base.VisitParameter(node);
        }
    }
}
