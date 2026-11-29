using System.IO.Compression;
using System.Xml;

namespace Morphy;

internal sealed partial class Conversion
{
    private static void ValidateOutput(string path, string target)
    {
        if (!File.Exists(path))
            throw new IOException("결과 파일이 생성되지 않았습니다. 암호가 걸렸거나 손상된 문서인지 확인하세요.");
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[16];
        var prefix = header[..file.ReadAtLeast(header, header.Length, false)];
        if (prefix.IsEmpty || !MatchesFormat(prefix, file, target))
            throw new IOException($"{target.ToUpperInvariant()} 결과의 형식을 확인하지 못했습니다. 결과를 저장하지 않았습니다.");
    }

    private static bool MatchesFormat(ReadOnlySpan<byte> prefix, Stream file, string target) => target switch
    {
        "pdf" => prefix.StartsWith("%PDF-"u8) && HasPdfEnd(file),
        "png" => prefix.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        "jpg" => prefix.StartsWith(new byte[] { 255, 216, 255 }),
        "bmp" => prefix.StartsWith("BM"u8),
        "gif" => prefix.StartsWith("GIF87a"u8) || prefix.StartsWith("GIF89a"u8),
        "webp" => prefix.Length >= 12 && prefix.StartsWith("RIFF"u8) && prefix[8..].StartsWith("WEBP"u8),
        "tiff" => prefix.StartsWith("II*\0"u8) || prefix.StartsWith("MM\0*"u8),
        "ico" => prefix.StartsWith("\0\0\u0001\0"u8),
        "avif" or "mp4" or "mov" or "m4a" => prefix.Length >= 12 && prefix[4..].StartsWith("ftyp"u8),
        "webm" or "mkv" => prefix.StartsWith(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }),
        "wav" => prefix.Length >= 12 && prefix.StartsWith("RIFF"u8) && prefix[8..].StartsWith("WAVE"u8),
        "mp3" => prefix.StartsWith("ID3"u8) || prefix.Length >= 2 && prefix[0] == 0xff && (prefix[1] & 0xe0) == 0xe0,
        "flac" => prefix.StartsWith("fLaC"u8),
        "ogg" or "opus" => prefix.StartsWith("OggS"u8),
        "hwp" => prefix.StartsWith(new byte[] { 208, 207, 17, 224, 161, 177, 26, 225 }),
        "hwpx" => HasPackagePart(file, "Contents/content.hpf"),
        "docx" => HasPackagePart(file, "word/document.xml"),
        "xlsx" => HasPackagePart(file, "xl/workbook.xml"),
        "pptx" => HasPackagePart(file, "ppt/presentation.xml"),
        "odt" or "ods" or "odp" => HasPackagePart(file, "content.xml"),
        "rtf" => prefix.StartsWith("{\\rtf"u8),
        "svg" => HasSvgRoot(file),
        _ => true
    };

    private static bool HasPdfEnd(Stream file)
    {
        Span<byte> tail = stackalloc byte[(int)Math.Min(4096, file.Length)];
        file.Position = file.Length - tail.Length;
        file.ReadExactly(tail);
        return tail.LastIndexOf("%%EOF"u8) >= 0;
    }

    private static bool HasPackagePart(Stream file, string name)
    {
        file.Position = 0;
        try
        {
            using var package = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            return package.GetEntry(name) is { Length: > 0 };
        }
        catch (InvalidDataException) { return false; }
    }

    private static bool HasSvgRoot(Stream file)
    {
        file.Position = 0;
        try
        {
            using var reader = XmlReader.Create(file, new XmlReaderSettings { XmlResolver = null });
            return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "svg"
                && reader.NamespaceURI == "http://www.w3.org/2000/svg";
        }
        catch (XmlException) { return false; }
    }
}
