// What a route that is not mapped answers conventions with: nothing to apply them to.
sealed class NoEndpoints :
    IEndpointConventionBuilder
{
    public void Add(Action<EndpointBuilder> convention)
    {
    }
}
