/// <summary>
/// Whether a caller is handed a document's file, and what it is served as. The row policy has
/// already said which documents a caller may list, and a file is fetched through it: nobody is
/// handed the file of a row they could not have read. This adds what listing does not settle.
/// </summary>
/// <remarks>
/// A repair firm goes on seeing the photos and quotes of a job it has finished, since they are its
/// record of the work, and is no longer handed the files: the job is over and it has no further
/// need of pictures of somebody's home. The check is asked before the row is read and is given the
/// key alone, so it reads what it needs itself, in one statement.
/// </remarks>
// begin-snippet: brindleAttachmentPolicy
sealed class DocumentFetchPolicy :
    IAttachmentPolicy<ClaimDocument>
{
    public bool Authorize(ScryAttachmentContext context)
    {
        var caller = context.Services.GetRequiredService<CurrentCaller>().Value;
        if (caller.Kind == CallerKind.Nobody ||
            context.KeyValues is not [int id])
        {
            return false;
        }

        var supplier = caller.Kind == CallerKind.Supplier ? caller.Id : 0;
        var document = context.Db
            .Set<ClaimDocument>()
            .Where(_ => _.Id == id)
            .Select(_ => new
            {
                _.ContentType,
                Working = _.Claim!.Jobs.Any(job =>
                    job.SupplierId == supplier &&
                    job.Status != JobStatus.Completed &&
                    job.Status != JobStatus.Cancelled)
            })
            .SingleOrDefault();
        if (document is null)
        {
            return false;
        }

        // One column holds pictures and pages alike, so the model declares no type for it and each
        // file is served as the type its row records. Read on a refusal too, so that refusing
        // takes as long as a file that is not there.
        context.ContentType = document.ContentType;
        return caller.Kind != CallerKind.Supplier || document.Working;
    }
}
// end-snippet
