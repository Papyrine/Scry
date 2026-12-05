static class AttributeExtensions
{
    /// <summary>
    /// Whether <paramref name="member"/> carries <typeparamref name="T"/>. Asks for the attribute's
    /// presence rather than constructing it, which is all a marker attribute is ever read for.
    /// </summary>
    /// <remarks>
    /// Answered through <see cref="Attribute.IsDefined(MemberInfo, Type, bool)"/> rather than
    /// <see cref="MemberInfo.IsDefined"/>, which is what makes <paramref name="inherit"/> mean the
    /// same here as it does to <c>GetCustomAttribute</c>: only the former walks an overridden
    /// property's base declarations.
    /// </remarks>
    public static bool HasAttribute<T>(this MemberInfo member, bool inherit = true)
        where T : Attribute =>
        Attribute.IsDefined(member, typeof(T), inherit);

    /// <summary>
    /// The attribute <paramref name="type"/> itself declares that implements <typeparamref name="T"/>,
    /// which is how a generic attribute such as <c>[ReturnableWith&lt;TPolicy&gt;]</c> is found without
    /// knowing its type argument. The compiler holds <c>AllowMultiple = false</c> across type
    /// arguments, so there is at most one.
    /// </summary>
    public static T? Declared<T>(this Type type)
        where T : class =>
        type.GetCustomAttributes(inherit: false).OfType<T>().SingleOrDefault();

    /// <summary>
    /// The attributes <paramref name="member"/> carries that implement <typeparamref name="T"/>, which is
    /// how <c>[Masked]</c> and <c>[Masked&lt;TPolicy&gt;]</c>, two attribute types, are read as one mark.
    /// <paramref name="inherit"/> walks an overridden property's base declarations, as it does for
    /// <see cref="HasAttribute{T}"/>.
    /// </summary>
    public static IEnumerable<T> AttributesOf<T>(this MemberInfo member, bool inherit = true)
        where T : class =>
        Attribute.GetCustomAttributes(member, inherit).OfType<T>();
}
