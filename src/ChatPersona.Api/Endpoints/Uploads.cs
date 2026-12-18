using ChatPersona.Api.Services;
using ChatPersona.Core;
using ChatPersona.Core.Parsing;

namespace ChatPersona.Api.Endpoints;

internal sealed record UploadedChat(string FileName, ParseResult Chat, DateTime ConsentAcceptedAt, IFormCollection Form);

internal static class Uploads
{
    /// <summary>
    /// Reads a multipart upload with fields: file, consent ("true"), consentVersion (must match the
    /// current terms). Returns the parsed chat, or an error result to send back as-is.
    /// </summary>
    public static async Task<(UploadedChat? Upload, IResult? Error)> ReadAsync(HttpRequest request)
    {
        if (!request.HasFormContentType)
            return (null, Http.Problem(415, "multipart_required", "Send the chat as multipart/form-data with a 'file' field."));

        var form = await request.ReadFormAsync();

        if (!bool.TryParse(form["consent"], out var consent) || !consent)
            return (null, Http.Problem(400, "consent_required", "Accept the terms before importing a chat.",
                new { termsVersion = Terms.Version }));
        if (form["consentVersion"] != Terms.Version)
            return (null, Http.Problem(400, "terms_changed", "The terms have changed. Please read and accept them again.",
                new { termsVersion = Terms.Version }));

        var file = form.Files["file"];
        if (file is null || file.Length == 0)
            return (null, Http.Problem(400, "file_required", "Attach the exported chat (.txt or .zip) as 'file'."));

        var fileName = Path.GetFileName(file.FileName);
        try
        {
            await using var stream = file.OpenReadStream();
            var text = ExportReader.Read(stream, fileName);
            var chat = new WhatsAppParser(ParseOptionsFrom(form)).Parse(text);
            return (new UploadedChat(fileName, chat, DateTime.UtcNow, form), null);
        }
        catch (ChatImportException ex)
        {
            // A bad file is the user's problem to fix, not a server error: answer 400, don't log a crash.
            return (null, Http.Problem(ex.Code == "too_large" ? 413 : 400, ex.Code, ex.Message));
        }
    }

    /// <summary>Optional "dateOrder" field (dmy, mdy, ymd) lets the user fix a wrong guess.</summary>
    private static ParseOptions ParseOptionsFrom(IFormCollection form) => form["dateOrder"].ToString().ToLowerInvariant() switch
    {
        "dmy" => new ParseOptions { ForceDateOrder = DateOrder.DayMonthYear },
        "mdy" => new ParseOptions { ForceDateOrder = DateOrder.MonthDayYear },
        "ymd" => new ParseOptions { ForceDateOrder = DateOrder.YearMonthDay },
        _ => new ParseOptions(),
    };

    public static bool Flag(this IFormCollection form, string name) =>
        bool.TryParse(form[name], out var v) && v;
}
