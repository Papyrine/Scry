// What an agent is told about the wire format: enough to write a query without reading docs/wire-format.md.
// The closed sets — operators, nodes, functions, operators on values, constant tags — are read from the wire
// types themselves, so what the agent is told can never drift from what the server reads.
static class ScryMcpGrammar
{
    public static string Instructions(ScryMcpAccess access)
    {
        var builder = new StringBuilder(
            """
            This server answers queries over a data model through Scry. Everything it will read is on an
            allow-list: call `describe_schema` first, and name only the sources, members and enum values it
            lists. A query is a pipeline of operators over one source, sent to the `query` tool as JSON.
            Rejections name what was wrong: read the error, fix the query, and ask again.
            """);
        if (access == ScryMcpAccess.ReadWrite)
        {
            builder.Append(
                """


                Writes are commands, listed under `commands` in the schema. Send one with `send_command`.
                A command may answer `Pending`; ask for its outcome with `command_receipt`. `capabilities`
                says which commands this caller may send at all, and which of the schema's capabilities it
                has.
                """);
        }
        else
        {
            builder.Append(
                """


                `capabilities` says which of the capabilities the schema lists this caller has.
                """);
        }

        return builder.ToString();
    }

    public static string Query { get; } =
        $$"""
          Runs one query and answers its result as JSON: `{"kind": "List"|"Single"|"Scalar"|"Page", "payload": ...}`.

          `root` is a source name from `describe_schema`. `pipeline` is an array of operators, each an object
          with a `$type`, applied in order. At most one terminal operator (count, longCount, any, all, first,
          single, last, aggregate, page) and it must be last; without one the rows are answered as a list of every
          row the policies allow, so bound it with `take` or `page`. A `take` or page size above the server's
          maximum page size is refused, not reduced. A first, single or last that matched no row answers a
          null payload, and a single that matched more than one answers a null payload and `"multiple": true`.

          Operators ($type: payload):
            where: predicate  |  orderBy / thenBy: key, descending  |  skip / take: count
            select: projection  |  distinct  |  reverse  |  groupBy: keys (one key)
            count / longCount / any: predicate?  |  all: predicate  |  first / single / last: orDefault, predicate?
            aggregate: function, selector — functions {{Folds()}}; selector is a Node over the row
            page: size?, cursor? — the answer's `cursor` asks for the page after it and its `previous` for the
              page before, each sent as this `cursor` with the same ordering; one left out means there is none
            ignoreQueryFilters: first, at most once — also the rows the model's query filters hide (soft-deleted
              ones); refused where this server or this caller may not
            All operators: {{Discriminators<QueryOp>()}}

          Expressions (Node, by $type):
            member: {"$type":"member","path":"Name"} — a path of more than one segment is an array:
                    {"$type":"member","path":["Manager","Name"]}. Never a one-element array.
            const:  {"$type":"const","value":"100","tag":"Decimal"} — value is always a string, omitted for null.
                    Tags: {{Names<ClrTypeTag>()}}.
                    Enum values are their names: {"$type":"const","value":"FullTime","tag":"Enum"}.
                    Dates: "2026-09-03T00:00:00.0000000Z" (DateTime), "2026-09-03" (DateOnly).
            binary: {"$type":"binary","op":"GreaterThan","left":Node,"right":Node}
                    Ops: {{Names<BinaryOp>()}}.
            unary:  {"$type":"unary","op":"Not","operand":Node}. Ops: {{Names<UnaryOp>()}}.
            call:   {"$type":"call","function":"StringContains","target":Node,"arguments":[Node]}
                    Functions: {{Names<KnownFunction>()}}.
            subquery: over a collection member, with paths inside it read from the element:
                    {"$type":"subquery","path":"Orders","function":"Any","predicate":Node?,"selector":Node?}
                    Functions: {{Names<SubqueryFn>()}}.
            conditional: {"$type":"conditional","test":Node,"ifTrue":Node,"ifFalse":Node}
            All nodes: {{Discriminators<Node>()}}


          """ +
        """
          Projection (select): {"members":[...]}. A member read under its own name is a bare string
          ("Name"); anything else is {"name":"ManagerName","value":{"$type":"node","node":Node}}, or a
          nested object: {"name":"Manager","value":{"$type":"nested","path":"Manager","projection":{"members":["Name"]}}},
          which can hold another, its path starting from where the outer one's ends.

          Examples:
            Active employees by name, first 10, two columns:
              root "Employee", pipeline [
                {"$type":"where","predicate":{"$type":"member","path":"Active"}},
                {"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},
                {"$type":"take","count":10},
                {"$type":"select","projection":{"members":["Name",{"name":"Department","value":{"$type":"node","node":{"$type":"member","path":["Department","Name"]}}}]}}]
            How many orders over 100:
              root "Order", pipeline [{"$type":"count","predicate":{"$type":"binary","op":"GreaterThan",
                "left":{"$type":"member","path":"Amount"},"right":{"$type":"const","value":"100","tag":"Decimal"}}}]
            Names starting with A:
              {"$type":"where","predicate":{"$type":"call","function":"StringStartsWith",
                "target":{"$type":"member","path":"Name"},"arguments":[{"$type":"const","value":"A","tag":"String"}]}}
          """;

    public const string DescribeSchema =
        """
        Describes everything this server will answer: the sources a query may start from, each type's
        members (with their types, and which are navigations or collections), the enums and their values,
        the capabilities, and the commands where this agent may write. Call this before writing a query.
        """;

    public const string SendCommand =
        """
        Sends one command, named as `describe_schema` lists it under `commands`, with its properties as
        `payload` (camel-cased). Answers the command's receipt: `Completed` with its `result`, `Failed` with
        its `error`, or `Pending` with the `id` to ask `command_receipt` about.
        """;

    public const string CommandReceipt =
        """
        Answers the receipt of a command this caller sent, by the `id` its first receipt carried: `Pending`
        while it is still being handled, then `Completed` or `Failed`.
        """;

    public const string CommandMailbox =
        """
        Lists the commands the server is keeping for this caller, whichever client sent them: each still
        `Pending`, and each that finished and has not been acknowledged, with its receipt. An outcome is
        listed again by every call until `acknowledge_commands` names it.
        """;

    public const string AcknowledgeCommands =
        """
        Says the outcomes of these commands were read, by the `ids` `command_mailbox` listed them under, so
        they are not listed again. An id that is not this caller's, or has not finished, changes nothing.
        Answers how many were acknowledged.
        """;

    public static string Capabilities(ScryMcpAccess access)
    {
        if (access != ScryMcpAccess.ReadWrite)
        {
            return
                """
                Lists the capabilities `describe_schema` names that this caller has at all, under `commands`,
                and why it lacks each of the others, under `refused`. Advisory: one aimed at a row can still be
                refused for that row, as the row's `Can` member for it says.
                """;
        }

        return
            """
            Lists the commands this caller may send at all, and the capabilities `describe_schema` names that it
            has, in one list by name under `commands`; `refused` says why it lacks each of the others.
            Advisory: a command is decided again when it is sent, and one aimed at a row can still be refused
            for that row. While the server takes no commands, its `readOnly` says why.
            """;
    }

    // What the aggregate terminal folds by: every aggregate but the two it does not carry — a count has
    // its own operator, and joining text is a grouped aggregate only.
    static string Folds() =>
        string.Join(", ", Enum.GetNames<AggregateFn>().Where(_ => _ is not (nameof(AggregateFn.Count) or nameof(AggregateFn.Join))));

    static string Names<T>()
        where T : struct, Enum =>
        string.Join(", ", Enum.GetNames<T>());

    static string Discriminators<T>() =>
        string.Join(
            ", ",
            typeof(T)
                .GetCustomAttributes(typeof(JsonDerivedTypeAttribute), false)
                .Cast<JsonDerivedTypeAttribute>()
                .Select(_ => _.TypeDiscriminator));
}
