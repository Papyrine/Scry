/// <summary>Something the tool stops for, with what to tell whoever ran it.</summary>
sealed class ToolException(string message, int code = Tool.Failed) :
    Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// A command line, read: the command, what follows it bare, and its options. Each command is held to
/// the options it has, so a mistyped one is said and not ignored.
/// </summary>
sealed class Arguments
{
    static readonly string[] everywhere = ["url", "as", "key"];

    // What each command takes: options with a value, then options that are switches.
    static readonly Dictionary<string, (string[] Valued, string[] Switches, int Bare)> commands = new()
    {
        ["help"] = ([], [], 0),
        ["whoami"] = ([], [], 0),
        ["export"] = (["stage", "loss", "channel", "text", "out"], [], 0),
        ["watch"] = (["over", "answers"], [], 1),
        ["mailbox"] = ([], ["follow", "acknowledge"], 0),
        ["screen"] = ([], ["no-wait"], 1),
        ["soak"] = (["clients", "seconds", "rounds"], [], 0)
    };

    readonly Dictionary<string, string> options = [];
    readonly HashSet<string> switches = [];
    readonly List<string> bare = [];

    public string Command { get; private set; } = "help";

    public string? this[string option] => options.GetValueOrDefault(option);

    public bool Has(string name) => switches.Contains(name);

    /// <summary>What follows the command bare, by position. Each command says how many it needs.</summary>
    public string Bare(int index) => bare[index];

    public int Number(string option, int otherwise)
    {
        if (this[option] is not { } text)
        {
            return otherwise;
        }

        if (int.TryParse(text, out var number) &&
            number > 0)
        {
            return number;
        }

        throw new ToolException($"--{option} is a whole number above nought, and '{text}' is not.", Tool.Misused);
    }

    public T Choice<T>(string option, T otherwise)
        where T : struct, Enum
    {
        if (this[option] is not { } text)
        {
            return otherwise;
        }

        // By name only: a number would be taken as whichever value happens to have it.
        if (!int.TryParse(text, out _) &&
            Enum.TryParse<T>(text, ignoreCase: true, out var value))
        {
            return value;
        }

        throw new ToolException($"--{option} is one of {string.Join(", ", Enum.GetNames<T>())}, and '{text}' is none of them.", Tool.Misused);
    }

    public static bool TryParse(string[] args, out Arguments arguments, out string wrong)
    {
        arguments = new();
        wrong = "";
        if (args.Length == 0 ||
            args[0] is "--help" or "-h" or "-?")
        {
            return true;
        }

        var command = args[0];
        if (!commands.TryGetValue(command, out var takes))
        {
            wrong = $"There is no '{command}' command.";
            return false;
        }

        arguments.Command = command;
        for (var index = 1; index < args.Length; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                arguments.bare.Add(argument);
                continue;
            }

            var name = argument[2..];
            if (takes.Switches.Contains(name))
            {
                arguments.switches.Add(name);
                continue;
            }

            if (!takes.Valued.Contains(name) &&
                !everywhere.Contains(name))
            {
                wrong = $"'{command}' has no {argument} option.";
                return false;
            }

            if (index + 1 == args.Length)
            {
                wrong = $"{argument} needs a value after it.";
                return false;
            }

            arguments.options[name] = args[++index];
        }

        if (arguments.bare.Count != takes.Bare)
        {
            wrong = takes.Bare == 0
                ? $"'{command}' takes nothing but options, and was given '{arguments.bare[0]}'."
                : $"'{command}' takes one thing after it, and was given {(arguments.bare.Count == 0 ? "none" : "more")}.";
            return false;
        }

        return true;
    }
}
