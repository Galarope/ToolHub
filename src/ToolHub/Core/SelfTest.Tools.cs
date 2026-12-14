using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using ToolHub.Features.AppUpdates;
using ToolHub.Features.ClipHistory;
using ToolHub.Features.Palette;
using ToolHub.Features.PdfTools;

namespace ToolHub.Core;

/// <summary>Tests de la palette, du presse-papiers, des outils PDF et des mises à jour winget.</summary>
internal static partial class SelfTest
{
    private static async Task TestPalette(string outDir, StringBuilder report)
    {
        try
        {
            var cmds = PaletteCatalog.Build();
            var usage = new Dictionary<string, int>();
            string First(string q) => PaletteMatcher.Rank(cmds, q, usage).FirstOrDefault()?.Id ?? "(aucun)";
            var checks = new (string q, Func<string, bool> ok)[]
            {
                ("", id => id == "open"),
                ("cap zon", id => id == "capture.region"),
                ("pipette", id => id.Contains("colorpicker")),
                ("parametres", id => id == "page.settings"),
                ("PRESSE", id => id.Contains("clipboard")),
                ("ocr", id => id.Contains("ocr")),
                ("pdf", id => id == "page.pdftools" || id == "page.converter"),
                ("maj logiciels", id => id.Contains("updates")),
                ("cuz", id => id == "capture.region"),
                ("renom", id => id == "page.rename"),
            };
            var bad = checks.Where(c => !c.ok(First(c.q))).Select(c => $"« {c.q} » → {First(c.q)}").ToList();
            bool noMatch = PaletteMatcher.Rank(cmds, "zzzqqq", usage).Count == 0;
            // La fréquence d'usage départage : « capture » → la plus utilisée passe devant.
            usage["capture.full"] = 20;
            bool usageWins = First("captur") == "capture.full";
            bool pagesListed = App.NavEntries.All(e => cmds.Any(c => c.Id == "page." + e.Key));

            PaletteWindow.Toggle();
            await Settle();
            var win = Application.Current.Windows.OfType<PaletteWindow>().FirstOrDefault();
            if (win is not null) Snap(win, Path.Combine(outDir, "palette.png"));
            PaletteWindow.Toggle();
            await Settle();
            bool closed = !PaletteWindow.IsOpen;

            bool ok = bad.Count == 0 && noMatch && usageWins && pagesListed && win is not null && closed;
            report.AppendLine(ok
                ? $"[PALETTE OK] {cmds.Count} commandes, classement attendu sur {checks.Length} requêtes, usage pris en compte, fenêtre ouverte/fermée"
                : $"[PALETTE KO] {string.Join(" ; ", bad)} sansRésultat={noMatch} usage={usageWins} pages={pagesListed} fenêtre={win is not null} fermée={closed}");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] palette : {ex}"); }
    }

    private static async Task TestClipHistory(string outDir, StringBuilder report)
    {
        var s = App.Settings.Clipboard;
        int oldMax = s.MaxItems;
        try
        {
            var h = App.ClipHistory;
            foreach (var i in h.Items.ToList()) h.Remove(i);
            var t1 = h.Ingest(new ClipSnapshot(ClipKind.Text, "Bonjour le monde", Html: "<b>Bonjour</b>", Source: "Notepad"));
            var img = new WriteableBitmap(320, 200, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            var px = new byte[320 * 200 * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i] = (byte)(i % 251); px[i + 1] = 120; px[i + 2] = (byte)(i / 997 % 255); px[i + 3] = 255; }
            img.WritePixels(new Int32Rect(0, 0, 320, 200), px, 320 * 4, 0);
            var i1 = h.Ingest(new ClipSnapshot(ClipKind.Image, Image: img, Source: "Paint"));
            var i2 = h.Ingest(new ClipSnapshot(ClipKind.Image, Image: img.Clone()));
            var f1 = h.Ingest(new ClipSnapshot(ClipKind.Files, Files: [@"C:\Windows\notepad.exe", @"C:\Windows\explorer.exe"]));
            var t2 = h.Ingest(new ClipSnapshot(ClipKind.Text, "Bonjour le monde"));
            bool dedupe = t1 is not null && ReferenceEquals(t1, t2) && ReferenceEquals(i1, i2) && h.Items.Count == 3 && h.Items[0] == t1;
            bool imageSaved = i1 is not null && File.Exists(i1.ImagePath) && i1.Thumbnail is not null;
            bool formatted = t1!.HasFormatting && t1.Html == "<b>Bonjour</b>";
            bool blank = h.Ingest(new ClipSnapshot(ClipKind.Text, "   ")) is null;

            h.TogglePin(t1);
            s.MaxItems = 5;
            for (int k = 0; k < 12; k++) h.Ingest(new ClipSnapshot(ClipKind.Text, "Élément " + k));
            bool pruned = h.Items.Count(i => !i.Pinned) == 5 && h.Items.Contains(t1) && !File.Exists(i1!.ImagePath);

            var exclude1 = new DataObject(); exclude1.SetData(DataFormats.UnicodeText, "secret"); exclude1.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream([0]));
            var exclude2 = new DataObject(); exclude2.SetData(DataFormats.UnicodeText, "secret"); exclude2.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(0)));
            var allowed = new DataObject(); allowed.SetData(DataFormats.UnicodeText, "normal"); allowed.SetData("CanIncludeInClipboardHistory", new MemoryStream(BitConverter.GetBytes(1)));
            bool excluded = ClipHistoryService.IsExcluded(exclude1) && ClipHistoryService.IsExcluded(exclude2) && !ClipHistoryService.IsExcluded(allowed);
            bool search = f1 is not null && f1.Matches("explorer") && !t1.Matches("explorer") && f1.Preview.StartsWith("notepad.exe");

            h.SaveNow();
            var json = File.ReadAllText(Path.Combine(ClipHistoryService.Folder, "history.json"));
            bool saved = json.Contains("Élément 11") && json.Contains("Bonjour le monde");

            App.Shell.Navigate("clipboard");
            await Settle();
            Snap(App.Shell, Path.Combine(outDir, "clipboard-rempli.png"));
            h.ShowPopup();
            await Settle();
            var popup = Application.Current.Windows.OfType<ClipPopup>().FirstOrDefault();
            if (popup is not null) Snap(popup, Path.Combine(outDir, "clipboard-popup.png"));
            popup?.Close();

            // Écoute réelle (AddClipboardFormatListener) : le presse-papiers est restauré ensuite.
            string live = "ignoré (le presse-papiers contient autre chose que du texte)";
            bool liveOk = true;
            bool hadText = Clipboard.ContainsText();
            bool hadOther = !hadText && (Clipboard.GetDataObject()?.GetFormats().Length ?? 0) > 0;
            if (!hadOther)
            {
                string? previous = hadText ? Clipboard.GetText() : null;
                bool wasEnabled = s.Enabled;
                try
                {
                    s.Enabled = true;
                    h.Apply();
                    string marker = "ToolHub test " + Guid.NewGuid().ToString("N")[..6];
                    Clipboard.SetText(marker);
                    await Task.Delay(900);
                    bool seen = h.Items.FirstOrDefault()?.Text == marker;
                    var secret = new DataObject();
                    secret.SetData(DataFormats.UnicodeText, "mot de passe");
                    secret.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream([0]));
                    Clipboard.SetDataObject(secret, true);
                    await Task.Delay(900);
                    bool skipped = !h.Items.Any(i => i.Text == "mot de passe");
                    liveOk = h.IsListening && seen && skipped;
                    live = $"écoute={h.IsListening} copie vue={seen} secret ignoré={skipped}";
                }
                finally
                {
                    s.Enabled = wasEnabled;
                    if (!wasEnabled) h.Apply();
                    try { if (previous is not null) Clipboard.SetText(previous); else Clipboard.Clear(); } catch { }
                }
            }

            bool ok = dedupe && imageSaved && formatted && blank && pruned && excluded && search && saved && popup is not null && liveOk;
            report.AppendLine(ok
                ? $"[PRESSE-PAPIERS OK] dédoublonnage texte/image, image enregistrée, mise en forme gardée, limite + épinglé, exclusions des gestionnaires de mots de passe, sauvegarde ; réel : {live}"
                : $"[PRESSE-PAPIERS KO] dedupe={dedupe} image={imageSaved} format={formatted} vide={blank} limite={pruned} exclusions={excluded} recherche={search} sauvegarde={saved} popup={popup is not null} réel : {live}");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] presse-papiers : {ex}"); }
        finally { s.MaxItems = oldMax; }
    }

    /// <summary>PDF de test : pages A4 (ou Letter paysage) avec un titre et une grande photo JPEG.</summary>
    private static void MakeTestPdf(string path, int pages, bool letterLandscape, string prefix)
    {
        using var doc = new PdfSharp.Pdf.PdfDocument();
        using var photo = new SixLabors.ImageSharp.Image<Rgb24>(2400, 3000);
        var rnd = new Random(7);
        photo.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < acc.Height; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                    row[x] = new Rgb24((byte)(x * 255 / 2400), (byte)(y * 255 / 3000), (byte)(128 + rnd.Next(-40, 40)));
            }
        });
        using var ms = new MemoryStream();
        photo.SaveAsJpeg(ms, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 95 });
        ms.Position = 0;
        using var ximg = XImage.FromStream(ms);

        for (int p = 0; p < pages; p++)
        {
            var page = doc.AddPage();
            if (letterLandscape) { page.Width = XUnit.FromInch(11); page.Height = XUnit.FromInch(8.5); }
            else { page.Width = XUnit.FromMillimeter(210); page.Height = XUnit.FromMillimeter(297); }
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawRectangle(XBrushes.SteelBlue, 40, 40, 60 + p * 40, 30);
            gfx.DrawImage(ximg, 40, 90, 240, 300);
        }
        doc.Save(path);
    }

    private static async Task TestPdfTools(string outDir, StringBuilder report)
    {
        try
        {
            var dir = Path.Combine(outDir, "pdf");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            string a = Path.Combine(dir, "A.pdf"), b = Path.Combine(dir, "B.pdf");
            MakeTestPdf(a, 3, false, "A");
            MakeTestPdf(b, 2, true, "B");

            // Assemblage : B1, A3 tournée, A1.
            var outPath = Path.Combine(dir, "assemblé.pdf");
            PdfEngine.Build([new PageRef(b, 0), new PageRef(a, 2, 90), new PageRef(a, 0, -90)], outPath, PdfImageQuality.Inchangees);
            bool built;
            using (var r = PdfReader.Open(outPath, PdfDocumentOpenMode.Import))
                built = r.PageCount == 3 && Math.Abs(r.Pages[0].MediaBox.Width - 792) < 1 && r.Pages[1].Rotate == 90 && r.Pages[2].Rotate == 270 && Math.Abs(r.Pages[1].MediaBox.Width - 595) < 2;

            // Écrire par-dessus une source.
            var copy = Path.Combine(dir, "copie.pdf");
            File.Copy(a, copy);
            PdfEngine.Build([new PageRef(copy, 1)], copy, PdfImageQuality.Inchangees);
            bool overwrite = PdfEngine.PageCount(copy) == 1;

            // Découpage.
            var groups = PdfEngine.SplitGroups(5, PdfSplitMode.ParGroupes, 2, "");
            var ranges = PdfEngine.SplitGroups(5, PdfSplitMode.Plages, 0, "1-2, 4-");
            bool split = groups.Count == 3 && groups[2].SequenceEqual([4]) && ranges.Count == 2 && ranges[1].SequenceEqual([3, 4])
                         && PdfEngine.SplitGroups(5, PdfSplitMode.UneParPage, 0, "").Count == 5;
            int rangeErrors = 0;
            foreach (var bad in new[] { "0-3", "3-2", "abc", "6", "" })
                try { PdfEngine.ParseRanges(bad, 5); } catch (FormatException) { rangeErrors++; }

            // Compression des images.
            var small = Path.Combine(dir, "A_compressé.pdf");
            var comp = PdfEngine.CompressFile(a, small, PdfImageQuality.Standard150);
            long before = new FileInfo(a).Length, after = new FileInfo(small).Length;
            var winDoc = await PdfThumbnails.LoadAsync(small);
            var thumb = await PdfThumbnails.RenderAsync(winDoc, 0, 300);
            bool compressed = comp.Recompressed >= 1 && after < before * 0.8 && thumb is not null && winDoc.PageCount == 3;
            var built2 = Path.Combine(dir, "écran.pdf");
            var comp2 = PdfEngine.Build([new PageRef(a, 0), new PageRef(b, 1)], built2, PdfImageQuality.Ecran96);

            // Page : chargement de deux PDF, miniatures.
            App.Shell.Navigate("pdftools");
            await Settle();
            bool pageOk = false;
            if (App.Shell.CurrentPage is PdfToolsPage page)
            {
                await page.AddFilesAsync([a, b]);
                page.Items[1].Rotation = 90;
                await Settle();
                pageOk = page.Items.Count == 5 && page.Items.All(i => i.Thumbnail is not null) && page.Items[4].Position == 5;
                Snap(App.Shell, Path.Combine(outDir, "pdftools-rempli.png"));
            }

            bool ok = built && overwrite && split && rangeErrors == 5 && compressed && comp2 is { Recompressed: >= 1 } && pageOk;
            report.AppendLine(ok
                ? $"[PDF OK] assemblage + rotations, réécriture d'une source, découpage, plages invalides refusées, images : {Format.Bytes(before)} → {Format.Bytes(after)} ({comp.Recompressed}/{comp.Images}), page avec miniatures"
                : $"[PDF KO] assemblage={built} réécriture={overwrite} découpage={split} erreurs={rangeErrors}/5 compression={compressed} ({before}→{after}, {comp.Recompressed}/{comp.Images}) écran={comp2?.Recompressed} page={pageOk}");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] outils PDF : {ex}"); }
    }

    private const string WingetSample =
        "\r   - \r   \\ \r   | \r                                                                                                                        \r" +
        "Name                                                         Id                           Version         Available     Source\r\n" +
        "------------------------------------------------------------------------------------------------------------------------------\r\n" +
        "Epic Games Launcher                                          EpicGames.EpicGamesLauncher  0.129.0         1.3.210.0     winget\r\n" +
        "Microsoft Visual C++ v14 Redistributable (x64) - 14.52.37025 Microsoft.VCRedist.2015+.x64 14.52.37025.0   14.52.37029.0 winget\r\n" +
        "微信 WeChat                                                    Tencent.WeChat               3.9.0           3.9.12        winget\r\n" +
        "Ubisoft Connect                                              Ubisoft.Connect              < 175.4.0.13459 175.4.0.13459 winget\r\n" +
        "4 upgrades available.\r\n" +
        "\r\n" +
        "The following packages have an upgrade available, but require explicit targeting for upgrade:\r\n" +
        "Name    Id              Version Available Source\r\n" +
        "------------------------------------------------\r\n" +
        "Discord Discord.Discord 1.0.9   1.0.9200  winget\r\n" +
        "2 package(s) have version numbers that cannot be determined. Use --include-unknown to see all results.\r\n";

    private static async Task TestWinget(string outDir, StringBuilder report)
    {
        try
        {
            var list = WingetService.Parse(WingetSample);
            AppUpdate? Get(string id) => list.FirstOrDefault(u => u.Id == id);
            bool parsed = list.Count == 5
                && Get("EpicGames.EpicGamesLauncher") is { Name: "Epic Games Launcher", Version: "0.129.0", Available: "1.3.210.0", Source: "winget" }
                && Get("Microsoft.VCRedist.2015+.x64") is { Name: "Microsoft Visual C++ v14 Redistributable (x64) - 14.52.37025", Available: "14.52.37029.0" }
                && Get("Tencent.WeChat") is { Name: "微信 WeChat", Version: "3.9.0", Available: "3.9.12" }
                && Get("Ubisoft.Connect") is { Version: "< 175.4.0.13459" }
                && Get("Discord.Discord") is { Available: "1.0.9200" };
            bool progress = WingetService.Describe("  ██████████▒▒▒▒▒  12.5 MB / 50.0 MB") == "Téléchargement 25 % (50 Mo)"
                            && WingetService.Describe("Starting package install...") == "Installation…"
                            && WingetService.Describe("   - ") is null;
            bool empty = WingetService.Parse("No installed package found matching input criteria.\r\n").Count == 0;

            // Vraie vérification (lecture seule) : winget doit répondre et sa sortie doit être lisible.
            var real = await WingetService.CheckAsync(false);
            string realText = real.Error ?? $"{real.Updates.Count} mise(s) à jour réelle(s) : {string.Join(", ", real.Updates.Take(4).Select(u => u.Id))}";
            App.Shell.Navigate("appupdates");
            await Settle();
            if (App.Shell.CurrentPage is AppUpdatesPage) Snap(App.Shell, Path.Combine(outDir, "appupdates-rempli.png"));

            bool ok = parsed && progress && empty && real.Error is null;
            report.AppendLine(ok
                ? $"[WINGET OK] tableau lu (colonnes, caractères larges, « < version », 2ᵉ tableau), progression ; {realText}"
                : $"[WINGET KO] lecture={parsed} ({string.Join(" | ", list.Select(u => $"{u.Name}/{u.Id}/{u.Version}/{u.Available}"))}) progression={progress} vide={empty} réel : {realText}");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] winget : {ex}"); }
    }
}
