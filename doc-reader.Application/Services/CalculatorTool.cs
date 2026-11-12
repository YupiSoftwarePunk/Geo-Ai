using System.Text.Json;

namespace doc_reader.Application.Services;

// Pure computation only. Access checks and explicit user confirmation belong to
// the server-side dispatcher before this class is ever connected to an API/model.
internal static class CalculatorTool
{
    internal static decimal Calculate(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object) throw InvalidArguments();
        string? operation = null;
        decimal left = 0, right = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            if (!seen.Add(property.Name)) throw InvalidArguments();
            switch (property.Name)
            {
                case "operation" when property.Value.ValueKind == JsonValueKind.String:
                    operation = property.Value.GetString();
                    break;
                case "left" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDecimal(out left):
                case "right" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDecimal(out right):
                    break;
                default:
                    throw InvalidArguments();
            }
        }
        if (seen.Count != 3 || operation is null) throw InvalidArguments();
        try
        {
            return operation switch
            {
                "add" => checked(left + right),
                "subtract" => checked(left - right),
                "multiply" => checked(left * right),
                "divide" when right != 0 => left / right,
                _ => throw InvalidArguments()
            };
        }
        catch (OverflowException) { throw InvalidArguments(); }
    }

    private static ArgumentException InvalidArguments() => new("Invalid calculator arguments.");
}
