The registered sequence is wrapped with `AsQueryable()`, so the pipeline runs in memory over LINQ to
Objects, with the same validation, shaping, and limits as a database source. Text operations run
ordinally there: prefix and suffix tests, searches, case conversion, three-way comparison, and text
that is ordered, sought past by a cursor, or aggregated by `Min`, `Max` or a string join. So, as with a
database source, the answer does not depend on the request's culture.
