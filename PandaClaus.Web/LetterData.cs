using System.Text.Json;
using System.Text.Json.Serialization;

namespace PandaClaus.Web;

public class LetterData
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public List<string> SupportImageIds { get; set; } = new();

    public static LetterData Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new LetterData();

        try
        {
            return JsonSerializer.Deserialize<LetterData>(json, JsonOptions) ?? new LetterData();
        }
        catch (JsonException)
        {
            return new LetterData();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}
