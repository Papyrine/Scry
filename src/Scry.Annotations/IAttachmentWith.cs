/// <summary>
/// What the server reads off an <see cref="Scry.AttachmentWithAttribute{TPolicy}"/> without knowing its
/// type argument.
/// </summary>
interface IAttachmentWith
{
    Type Policy { get; }
}
