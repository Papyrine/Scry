using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;

/// <summary>
/// Where Data Protection keeps its keys: the claims database. A sign-in cookie is encrypted with one
/// of them, so a node can only read a cookie written with a key it has. On a node's own disk, which
/// is the default, each node has its own, and a caller signed in on one is a stranger to the next.
/// </summary>
/// <remarks>
/// The keys are stored as Data Protection wrote them, which is unencrypted unless the host says
/// otherwise. docs/security.md says what to add for production: a key that wraps them, held outside
/// the database.
/// </remarks>
sealed class DatabaseKeys(IServiceScopeFactory scopes) :
    IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopes.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ClaimsContext>();
        return
        [
            .. context.SigningKeys
                .AsNoTracking()
                .OrderBy(_ => _.Id)
                .Select(_ => _.Xml)
                .AsEnumerable()
                .Select(XElement.Parse)
        ];
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var scope = scopes.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ClaimsContext>();
        context.SigningKeys.Add(
            new()
            {
                Name = friendlyName,
                Xml = element.ToString(SaveOptions.DisableFormatting)
            });
        context.SaveChanges();
    }
}
