/// <summary>
/// The source of a model with a comment in every place a client can see one, and in every place it
/// cannot. Compiled by the generator's tests and by the server's, which read the same documentation file
/// by different means and have to carry the same text.
/// </summary>
static class CommentedSource
{
    public const string Text =
        """
        using System;
        using System.Collections.Generic;
        using Scry;

        namespace Commented
        {
            /// <summary>What every row has. Not opted in, so a client never hears of it.</summary>
            public abstract class Entity<TKey>
            {
                /// <summary>The key of the row, a <typeparamref name="TKey"/>.</summary>
                public TKey Id { get; set; } = default!;

                /// <summary>When the row was written, in UTC.</summary>
                public virtual DateTime Written { get; set; }

                /// <summary>What the row may be called by.</summary>
                public virtual string Title { get; set; } = "";

                /// <summary>Anything else there is to say.</summary>
                public virtual string Note { get; set; } = "";
            }

            public interface IPriced
            {
                /// <summary>What it costs, before tax.</summary>
                decimal Price { get; }
            }

            /// <summary>
            /// Something for sale.
            /// <para>Priced by <see cref="Price"/>, in a <see cref="Category"/>, and never below <see cref="Cost"/>.</para>
            /// <list type="bullet">
            /// <item><term>Listed</term><description>Shown to everyone.</description></item>
            /// <item>Withdrawn: see <see cref="Status.Withdrawn"/>.</item>
            /// </list>
            /// </summary>
            /// <remarks>Stored in the legacy catalogue.</remarks>
            [Queryable]
            public class Product : Entity<int>, IPriced
            {
                /// <inheritdoc/>
                public decimal Price { get; set; }

                /// <summary>What it cost us. Hidden, and so is this.</summary>
                [QueryIgnore]
                public decimal Cost { get; set; }

                /// <summary>The <see cref="Status"/> it is in, or <see langword="null"/>; since <see cref="DateOnly.MinValue"/>.</summary>
                public Status? Status { get; set; }

                /// <summary>Where <see cref="Warehouse"/> keeps it, by <see cref="Warehouse.Shelf">shelf</see>.</summary>
                public string Location { get; set; } = "";

                /// <summary>What it is filed under.</summary>
                public Category? Category { get; set; }

                // Overridden with no comment of its own, so it has the one it overrides.
                public override string Title { get; set; } = "";

                /// <inheritdoc cref="Entity{TKey}.Note"/>
                public override string Note { get; set; } = "";

                /// <summary>Written by the <see cref="Written"/> of <see cref="Product"/>; see <see href="https://example.com/why">why</see> and <see href="https://example.com/how"/>.</summary>
                public override DateTime Written { get; set; }

                public int Undocumented { get; set; }

                /// <remarks>Only remarks, which are not carried.</remarks>
                public int Remarked { get; set; }

                /// <summary>   </summary>
                public int Blank { get; set; }

                /// <summary>How big it is.</summary>
                public Size Size { get; set; } = new();
            }

            /// <summary>Where things are kept. Not opted in.</summary>
            public class Warehouse
            {
                public string Shelf { get; set; } = "";
            }

            /// <summary>A heading products are filed under, by <see cref="Product.Title"/>.</summary>
            [Queryable(Name = "Categories")]
            public class Category
            {
                public int Id { get; set; }

                /// <summary>
                /// The heading,
                ///    as it is   printed.
                /// </summary>
                [Obsolete("Use the code.")]
                public string Name { get; set; } = "";
            }

            /// <inheritdoc/>
            [Queryable]
            public class Bundle : Product
            {
                /// <inheritdoc cref="Product.Location"/>
                public string Crate { get; set; } = "";

                /// <inheritdoc cref="Product.Cost"/>
                public int Saving { get; set; }
            }

            /// <summary>How big something is.</summary>
            [QueryableComplex]
            public class Size
            {
                /// <summary>In millimetres.</summary>
                public int Width { get; set; }
            }

            /// <summary>What is sold, by month.</summary>
            /// <param name="Month">The month, as a number.</param>
            [QueryableView]
            public record Sales(int Month)
            {
                /// <summary>How many.</summary>
                public int Count { get; set; }
            }

            /// <summary>The state a product is in.</summary>
            public enum Status
            {
                /// <summary>For sale.</summary>
                Listed = 2,

                // Declared after a value above its own, which the two sides list the other way round.
                Held = 1,

                /// <summary>No longer for sale: once <see cref="Listed"/>, for <see cref="Product"/>s.</summary>
                Withdrawn = 3
            }

            /// <summary>Changes what a <see cref="Product"/> costs, as <see cref="Repriced"/> says.</summary>
            [Command(typeof(Product), Name = "Reprice", Result = typeof(Repriced))]
            public class RepriceProduct
            {
                /// <summary>The product's key.</summary>
                public int Id { get; set; }

                /// <summary>The new price. Checked against <see cref="Margin"/>.</summary>
                public decimal Price { get; set; }

                /// <summary>A picture of the new tag.</summary>
                [CommandFile(100_000, "image/png")]
                public ScryFile? Tag { get; set; }

                /// <summary>Filled in by the server.</summary>
                [CommandIgnore]
                public decimal Margin { get; set; }
            }

            /// <summary>What a product cost before <see cref="RepriceProduct"/>.</summary>
            public class Repriced
            {
                /// <summary>The price it had.</summary>
                public decimal Before { get; set; }
            }

            /// <summary>Seeing what is withdrawn.</summary>
            [Capability(typeof(Product))]
            public class SeeWithdrawn;

            public partial class Outer
            {
                /// <summary>Declared inside another type.</summary>
                [Queryable]
                public class Nested
                {
                    public int Id { get; set; }

                    /// <summary>The same as any other.</summary>
                    public string Name { get; set; } = "";
                }
            }
        }
        """;
}
