using System.IO.Compression;
using System.Text;

namespace ChatPersona.Core.Parsing;

/// <summary>
/// Reads the chat text out of whatever the user shared: a plain .txt, or the .zip WhatsApp
/// makes when "Include media" is chosen. Media files inside the zip are never read.
/// </summary>
public static class ExportReader
{
    /// <summary>Largest upload accepted (the zip may hold media; the text itself is far smaller).</summary>
    public const long MaxUploadBytes = 200L * 1024 * 1024;

    /// <summary>Largest chat text accepted once extracted (about 1 million messages).</summary>
    public const long MaxTextBytes = 100L * 1024 * 1024;

    public static string ReadFile(string path)
    {
        if (!File.Exists(path))
            throw new ChatImportException("file_missing", $"File not found: {path}");
        using var stream = File.OpenRead(path);
        return Read(stream, Path.GetFileName(path));
    }

    public static string Read(Stream stream, string fileName)
    {
        if (stream.CanSeek && stream.Length > MaxUploadBytes)
            throw new ChatImportException("too_large", "The file is larger than 200 MB. Export the chat again without media.");

        // Zip files start with "PK". Check the bytes, not just the name.
        var buffered = stream.CanSeek ? stream : CopyToMemory(stream);
        var isZip = LooksLikeZip(buffered) || fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        buffered.Position = 0;

        return isZip ? ReadZip(buffered) : ReadText(buffered);
    }

    private static string ReadZip(Stream stream)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException)
        {
            throw new ChatImportException("bad_zip", "The zip file is damaged. Export the chat again.");
        }

        using (zip)
        {
            var textEntries = zip.Entries
                .Where(e => e.FullName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && !e.FullName.StartsWith("__MACOSX"))
                .ToList();
            if (textEntries.Count == 0)
                throw new ChatImportException("no_chat_in_zip", "The zip has no chat text file inside.");

            // iPhone names it _chat.txt; Android names it "WhatsApp Chat with <name>.txt".
            var entry = textEntries.FirstOrDefault(e => e.Name.Equals("_chat.txt", StringComparison.OrdinalIgnoreCase))
                        ?? textEntries.FirstOrDefault(e => e.Name.StartsWith("WhatsApp Chat", StringComparison.OrdinalIgnoreCase))
                        ?? textEntries.OrderByDescending(e => e.Length).First();

            if (entry.Length > MaxTextBytes)
                throw new ChatImportException("too_large", "The chat text is too large to import.");

            using var entryStream = entry.Open();
            return ReadText(entryStream);
        }
    }

    private static string ReadText(Stream stream)
    {
        // WhatsApp writes UTF-8. detectEncodingFromByteOrderMarks handles a BOM if one is present.
        using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = reader.ReadToEnd();
        if (text.Length == 0)
            throw new ChatImportException("empty_file", "The file is empty.");
        if (text.Contains('\0'))
            throw new ChatImportException("not_text", "This file is not a text chat export.");
        return text;
    }

    private static bool LooksLikeZip(Stream s)
    {
        if (s.Length < 4) return false;
        s.Position = 0;
        Span<byte> head = stackalloc byte[2];
        var read = s.Read(head);
        s.Position = 0;
        return read == 2 && head[0] == (byte)'P' && head[1] == (byte)'K';
    }

    private static MemoryStream CopyToMemory(Stream s)
    {
        var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        long total = 0;
        while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += n;
            if (total > MaxUploadBytes)
                throw new ChatImportException("too_large", "The file is larger than 200 MB. Export the chat again without media.");
            ms.Write(buffer, 0, n);
        }
        ms.Position = 0;
        return ms;
    }
}
