namespace Scry;

public sealed partial class ScryProcessor
{
    // Read the first time a description is asked for with comments, and kept: the file is written by the
    // build that wrote the assembly this process has loaded.
    Lazy<DocSummaries?> comments;

    /// <summary>
    /// Describes the surface without the model's comments, whatever
    /// <see cref="ScryOptions.DescribeComments"/> says. For what compares one description with another,
    /// where a reworded comment would read as a changed model.
    /// </summary>
    internal ScryIntrospection DescribeSurface() => Describe(comments: false);

    ScryIntrospection Describe(bool comments)
    {
        var description = schema.Describe(options);
        if (!comments ||
            this.comments.Value is not { } summaries)
        {
            return description;
        }

        return Schema.WithComments(description, summaries);
    }
}
