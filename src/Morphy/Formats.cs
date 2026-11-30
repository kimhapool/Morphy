namespace Morphy;

internal enum Family { Image, Video, Audio, Pdf, Hangul, Document, Sheet, Slides, Data, Unknown }
internal enum Engine { BuiltIn, OfficeText, Ffmpeg, LibreOffice, Rhwp, RhwpWithLibreOffice }
internal sealed record Format(string Key, string Name, Engine Engine = Engine.BuiltIn)
{
    public string Label => Key.ToUpperInvariant();
}

internal static class Formats
{
    private static readonly Format[] Image =
    [
        new("png", "PNG 이미지"), new("jpg", "JPEG 이미지"), new("webp", "WebP 이미지"),
        new("pdf", "PDF 문서"), new("avif", "AVIF 이미지"), new("gif", "GIF 이미지"),
        new("bmp", "비트맵 이미지"), new("tiff", "TIFF 이미지"), new("ico", "Windows 아이콘"),
        new("hwp", "한글 HWP 문서", Engine.Rhwp), new("hwpx", "한글 HWPX 문서", Engine.Rhwp)
    ];
    private static readonly Format[] Audio =
    [
        new("mp3", "MP3 오디오", Engine.Ffmpeg), new("wav", "WAV 오디오", Engine.Ffmpeg),
        new("m4a", "AAC 오디오", Engine.Ffmpeg), new("flac", "FLAC 무손실 오디오", Engine.Ffmpeg),
        new("ogg", "Ogg Vorbis 오디오", Engine.Ffmpeg), new("opus", "Opus 오디오", Engine.Ffmpeg)
    ];
    private static readonly Format[] Video =
    [
        new("mp4", "MP4 (H.264) 동영상", Engine.Ffmpeg), new("webm", "WebM (VP9) 동영상", Engine.Ffmpeg),
        new("mkv", "Matroska 동영상", Engine.Ffmpeg), new("mov", "QuickTime 동영상", Engine.Ffmpeg),
        Audio[0], Audio[1], new("gif", "GIF 애니메이션 (최대 30초)", Engine.Ffmpeg), ..Audio.Skip(2)
    ];
    private static readonly string[] PageImageKeys = ["png", "jpg", "webp", "tiff", "bmp", "avif", "gif"];
    public static bool IsPageImage(string key) => PageImageKeys.Contains(key);

    private static readonly Format[] PageImages = PageImageKeys.Select(key => Image.Single(format => format.Key == key)).ToArray();
    private static readonly Format[] HangulOutputs = [Image[^2], Image[^1]];
    private static readonly Format[] OfficeHangul =
        HangulOutputs.Select(format => format with { Engine = Engine.RhwpWithLibreOffice }).ToArray();
    private static readonly Format[] OfficePageImages =
        PageImages.Select(format => format with { Engine = Engine.LibreOffice }).ToArray();
    private static readonly Format[] EditableExports =
    [
        new("docx", "편집 가능한 Word 문서", Engine.RhwpWithLibreOffice),
        new("odt", "편집 가능한 OpenDocument 문서", Engine.RhwpWithLibreOffice),
        new("rtf", "서식 있는 텍스트", Engine.RhwpWithLibreOffice),
        new("txt", "텍스트", Engine.Rhwp), new("html", "HTML 문서", Engine.Rhwp),
        new("md", "Markdown 문서", Engine.Rhwp)
    ];
    private static readonly Format[] TableExports =
    [
        new("xlsx", "엑셀 통합 문서 (표 추출)", Engine.Rhwp),
        new("csv", "CSV (표 추출)", Engine.Rhwp), new("tsv", "TSV (표 추출)", Engine.Rhwp)
    ];
    private static readonly Format[] Pdf =
        [..PageImages, ..HangulOutputs, ..EditableExports, ..TableExports];
    private static readonly Format[] Hangul =
    [
        new("pdf", "PDF 문서", Engine.Rhwp),
        ..PageImages.Select(format => format with { Engine = Engine.Rhwp }),
        new("svg", "페이지별 SVG 그림", Engine.Rhwp),
        ..HangulOutputs, ..EditableExports, ..TableExports
    ];
    private static readonly Format[] Document =
    [
        new("pdf", "PDF 문서", Engine.LibreOffice), new("docx", "Word 문서", Engine.LibreOffice),
        new("odt", "OpenDocument 문서", Engine.LibreOffice), new("rtf", "서식 있는 텍스트", Engine.LibreOffice),
        new("txt", "텍스트", Engine.LibreOffice), ..OfficeHangul, ..OfficePageImages
    ];
    private static readonly Format[] Sheet =
    [
        Document[0], new("xlsx", "Excel 통합 문서", Engine.LibreOffice),
        new("ods", "OpenDocument 스프레드시트", Engine.LibreOffice), new("csv", "CSV (첫 시트)", Engine.LibreOffice),
        ..OfficeHangul, ..OfficePageImages
    ];
    private static readonly Format[] Slides =
    [
        Document[0], new("pptx", "PowerPoint 프레젠테이션", Engine.LibreOffice),
        new("odp", "OpenDocument 프레젠테이션", Engine.LibreOffice), ..OfficeHangul, ..OfficePageImages
    ];
    private static readonly Format[] Data =
    [
        new("csv", "쉼표로 구분된 표"), new("tsv", "탭으로 구분된 표"), new("json", "JSON 개체 배열"),
        Document[0], new("xlsx", "Excel 통합 문서"), ..OfficeHangul, ..OfficePageImages
    ];

    public static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant().TrimStart('.');

    public static string Canonical(string extension) => extension switch
    {
        "jpeg" or "jpe" or "jfif" => "jpg",
        "tif" => "tiff",
        _ => extension
    };

    public static Family Kind(string path) => Canonical(Extension(path)) switch
    {
        "png" or "jpg" or "webp" or "avif" or "gif" or "bmp" or "tiff" or "ico"
            or "heic" or "heif" or "psd" or "tga" or "dds" or "ppm" or "jp2" => Family.Image,
        "mp4" or "mov" or "webm" or "mkv" or "avi" or "wmv" or "m4v" or "mpg" or "mpeg"
            or "flv" or "ts" or "mts" or "m2ts" or "3gp" or "ogv" => Family.Video,
        "mp3" or "wav" or "m4a" or "flac" or "ogg" or "opus" or "aac" or "wma"
            or "aif" or "aiff" or "alac" or "amr" or "ac3" or "m4b" or "oga" => Family.Audio,
        "pdf" => Family.Pdf,
        "hwp" or "hwpx" => Family.Hangul,
        "doc" or "docx" or "odt" or "rtf" or "txt" or "fodt" => Family.Document,
        "xls" or "xlsx" or "ods" or "fods" => Family.Sheet,
        "ppt" or "pptx" or "odp" or "fodp" => Family.Slides,
        "csv" or "tsv" or "json" => Family.Data,
        _ => Family.Unknown
    };

    public static Format[] For(string path)
    {
        var extension = Canonical(Extension(path));
        var choices = Kind(path) switch
        {
            Family.Image => Image, Family.Video => Video, Family.Audio => Audio, Family.Pdf => Pdf, Family.Hangul => Hangul,
            Family.Document => Document, Family.Sheet => Sheet, Family.Slides => Slides,
            Family.Data => Data, _ => []
        };
        if (extension is "xls" or "xlsx")
            choices = [..choices, new("tsv", "탭으로 구분된 시트", Engine.OfficeText)];
        return choices.Where(format => format.Key != extension).Select(format => (extension, format.Key) switch
        {
            ("xls" or "xlsx", "csv") => format with { Engine = Engine.OfficeText, Name = "쉼표로 구분된 시트" },
            ("docx", "txt") => format with { Engine = Engine.OfficeText },
            _ => format
        }).ToArray();
    }

    public static Format[] Common(IReadOnlyList<string> files, Engines engines, bool onlyReady = true)
    {
        if (files.Count == 0) return [];
        var common = For(files[0]).Where(format => !onlyReady || engines.IsReady(format, files[0])).ToList();
        foreach (var file in files.Skip(1))
        {
            if (common.Count == 0) break;
            var choices = For(file);
            common.RemoveAll(format => !choices.Any(choice =>
                choice.Key == format.Key && (!onlyReady || engines.IsReady(choice, file))));
        }
        return common.ToArray();
    }
}
