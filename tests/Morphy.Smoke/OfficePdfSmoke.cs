using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Morphy;
using PdfSharp.Pdf.IO;

internal static class OfficePdfSmoke
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Presentation = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private const string Drawing = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string OfficeRels = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    internal static async Task RunAsync(string folder, string output, Conversion service)
    {
        var word = Path.Combine(folder, "Office-텍스트.docx");
        var slides = Path.Combine(folder, "Office-슬라이드.pptx");
        var workbook = Path.Combine(folder, "업무 문서.xlsx");
        var complex = Path.Combine(folder, "Office-복잡한 문서.docx");

        const string simpleBody = "<w:p><w:r><w:t>Office 한글 Text</w:t></w:r></w:p>";
        WritePackage(word, ("word/document.xml", $"<w:document xmlns:w='{Word}'><w:body>{simpleBody}</w:body></w:document>"));
        WritePackage(complex, ("word/document.xml", $"<w:document xmlns:w='{Word}'><w:body>{simpleBody}<w:p><w:r><w:drawing/></w:r></w:p></w:body></w:document>"));
        WritePackage(slides, ("ppt/presentation.xml", $"""
            <p:presentation xmlns:p="{Presentation}" xmlns:r="{OfficeRels}">
              <p:sldIdLst><p:sldId id="256" r:id="rId1"/></p:sldIdLst><p:sldSz cx="12192000" cy="6858000"/>
            </p:presentation>
            """),
            ("ppt/_rels/presentation.xml.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Target="slides/slide1.xml"/></Relationships>
            """),
            ("ppt/slides/slide1.xml", $"""
            <p:sld xmlns:p="{Presentation}" xmlns:a="{Drawing}"><p:cSld><p:spTree><p:sp>
              <p:spPr><a:xfrm><a:off x="914400" y="914400"/><a:ext cx="6858000" cy="914400"/></a:xfrm></p:spPr>
              <p:txBody><a:bodyPr/><a:p><a:r><a:rPr sz="2000"/><a:t>Slide 한글</a:t></a:r></a:p></p:txBody>
            </p:sp></p:spTree></p:cSld></p:sld>
            """));

        foreach (var (source, pages) in new[] { (word, 1), (workbook, 3), (slides, 1) })
        {
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            string? note = null;
            var files = await Task.Run(() => service.RunWithOptionsAsync(source, "pdf", output, false, CancellationToken.None,
                message => note = message));
            using var pdf = PdfReader.Open(files.Single(), PdfDocumentOpenMode.Import);
            if (pdf.PageCount != pages || pdf.Info.Creator != "Morphy" || note is null ||
                !hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))))
                throw new IOException($"Office PDF verification failed: {source}");
        }
        try
        {
            await service.RunAsync(complex, "pdf", output, CancellationToken.None);
            throw new IOException("Unrendered Word graphic was silently discarded.");
        }
        catch (OfficeLayoutException) { }
        var png = await service.RunAsync(slides, "png", output, CancellationToken.None);
        if (png.Length != 1 || new FileInfo(png[0]).Length == 0)
            throw new IOException("Page image render failed.");
        if (Directory.EnumerateDirectories(output, ".morphy-*").Any())
            throw new IOException("Office PDF staging files were left behind.");
        Console.WriteLine("PASS native DOCX, XLSX, PPTX, PDF to image, unsupported layout, source hash");
    }

    private static void WritePackage(string path, params (string Path, string Xml)[] parts)
    {
        using var package = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, xml) in parts)
        {
            using var writer = new StreamWriter(package.CreateEntry(name).Open());
            writer.Write(xml);
        }
    }
}
