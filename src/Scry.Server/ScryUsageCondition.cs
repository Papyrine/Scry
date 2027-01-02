namespace Scry;

/// <summary>
/// One filter a client put on a <see cref="ScryUsageShape"/>: a <c>Where</c>, or one side of an
/// <c>&amp;&amp;</c> in one, with its values taken out.
/// </summary>
/// <param name="Condition">
/// The filter as JSON, with the place in the shape's pipeline it was taken from. To be kept and handed
/// back as it is.
/// </param>
/// <param name="Seen">When it was sent, and how often.</param>
public sealed record ScryUsageCondition([Json] [property: Json] string Condition, ScryUsageSeen Seen);
