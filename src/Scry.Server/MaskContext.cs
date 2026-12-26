/// <summary>
/// Decides a query's masked members for one call: where each is shown, as its mask policy's condition
/// read against the row holding it. Each policy is asked once per call, however many members it decides
/// and however many times — or rows — the query reads them.
/// </summary>
/// <remarks>
/// A live query is one call per run, so what a masked member shows is decided again on every run, as a
/// capability is.
/// </remarks>
sealed class MaskContext(ScryPolicyContext context)
{
    Dictionary<MaskRule, LambdaExpression> asked = [];

    /// <summary>
    /// Where <paramref name="member"/> is shown, for the row <paramref name="owner"/>: its policy's
    /// condition, with every literal it wrote in bound as a parameter, as a capability's is.
    /// </summary>
    public Expression Visible(Member member, Expression owner)
    {
        var rule = member.Mask ??
                   throw new InvalidOperationException($"'{member.Name}' is masked with no policy, which startup refuses.");
        if (!asked.TryGetValue(rule, out var visible))
        {
            visible = MaskPolicy.Visible(rule, context);
            asked[rule] = visible;
        }

        return CapabilityContext.Inline(visible, owner);
    }
}

/// <summary>How a value is read only where a mask shows it.</summary>
static class Masking
{
    /// <summary>
    /// <paramref name="value"/> where <paramref name="shown"/> holds, and null everywhere else. A
    /// condition the database cannot call true — one over a null — falls to the null, so a mask fails
    /// closed. <paramref name="value"/> has to be able to carry the null already.
    /// </summary>
    public static Expression ShownOnly(Expression value, Expression shown) =>
        Expression.Condition(shown, value, Hidden(value, shown));

    // The null a hidden value reads as. A condition that reads nothing of the row — a rule about the
    // caller alone — EF evaluates while it compiles the query, keeping only the branch it chose; a bare
    // null left there makes whatever the query computes from the value evaluable too, and EF evaluates
    // that as well, faulting on the null. So that null is read off the row.
    //
    // And read so that the statement keeps it as an expression of the value's type. A null the
    // provider can settle while it writes the statement — the value where the value is null, say,
    // which it knows of a column that cannot be — is written as a bare NULL, and SQL Server refuses
    // one with no type as the operand of an aggregate and as the argument of a function: SUM(NULL).
    // So it is the value where the value is null, which is null wherever it is taken, with that test
    // compared with a bound value: one only the database can settle. Compared, and not joined with
    // `&&`, which EF evaluates as far as an operand it can evaluate decides it.
    static Expression Hidden(Expression value, Expression shown)
    {
        var none = Expression.Constant(null, value.Type);
        if (RowReader.Reads(shown))
        {
            return none;
        }

        return Expression.Condition(
            Expression.Equal(Expression.Equal(value, none), Parameterization.Parameterize(true, typeof(bool))),
            value,
            none);
    }

    // Whether an expression reads anything EF cannot evaluate while compiling: a lambda parameter — the
    // row, or an element of a set the policy reads — or a set itself.
    sealed class RowReader :
        ExpressionVisitor
    {
        bool reads;

        public static bool Reads(Expression expression)
        {
            var reader = new RowReader();
            reader.Visit(expression);
            return reader.reads;
        }

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (reads ||
                node is null)
            {
                return node;
            }

            if (node is ParameterExpression ||
                typeof(IQueryable).IsAssignableFrom(node.Type))
            {
                reads = true;
                return node;
            }

            return base.Visit(node);
        }
    }
}
