/// <summary>
/// What the server reads off a <see cref="Scry.ReturnableWithAttribute{TPolicy}"/> without knowing its
/// type argument.
/// </summary>
interface IReturnableWith
{
    Type Policy { get; }
    Scry.DeniedRowMode RootSingle { get; }
    Scry.DeniedRowMode RootList { get; }
    Scry.DeniedRowMode Navigation { get; }
    Scry.DeniedCollectionMode CollectionNavigation { get; }
}
