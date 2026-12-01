using Microsoft.AspNetCore.Mvc;
using PandaClaus.Web.Core;
using PandaClaus.Web.Services;

namespace PandaClaus.Web.Pages;

public class AdminModel : BasePageModel
{
    private readonly GoogleSheetsClient _client;
    private readonly ICsvExporter _csvExporter;
    private readonly BlobClient _blobClient;
    private readonly InPostApiClient _inPostApiClient;
    private readonly InPostShipmentRequestBuilder _shipmentRequestBuilder;
    private readonly EmailSender _emailSender;

    [BindProperty]
    public string LetterNumbers { get; set; }

    [BindProperty]
    public int LetterCount { get; set; }

    private readonly FeatureFlags _featureFlags;

    public bool AddLetterLinkVisible => _featureFlags.AddLetterLinkVisible;

    public IActionResult OnPostToggleAddLetterLink(bool enabled)
    {
        if (!IsAdmin)
        {
            return RedirectToPage("./Index");
        }

        _featureFlags.AddLetterLinkVisible = enabled;
        TempData["SuccessMessage"] = enabled
            ? "Link \"Dodaj list\" jest teraz widoczny dla wszystkich."
            : "Link \"Dodaj list\" jest teraz widoczny tylko dla administratora.";
        return RedirectToPage("./Admin");
    }

    public AdminModel(GoogleSheetsClient client, ICsvExporter csvExporter, BlobClient blobClient,
        InPostApiClient inPostApiClient, InPostShipmentRequestBuilder shipmentRequestBuilder, FeatureFlags featureFlags,
        EmailSender emailSender)
    {
        _featureFlags = featureFlags;
        _client = client;
        _csvExporter = csvExporter;
        _blobClient = blobClient;
        _inPostApiClient = inPostApiClient;
        _shipmentRequestBuilder = shipmentRequestBuilder;
        _emailSender = emailSender;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!IsAdmin)
        {
            return RedirectToPage("./Index");
        }

        return Page();
    }

    public async Task<IActionResult> OnPostExportNextAsync(int letterCount)
    {
        if (IsAdmin)
        {
            var letters = (await _client.FetchLetters())
                .Where(l => l.Status == LetterStatus.SPAKOWANE)
                .Take(letterCount);
            return await GenerateFileAndUpdateStatus(letters);
        }

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostExportFromNumbersAsync(string letterNumbers)
    {
        if (IsAdmin)
        {
            var letterNumbersSeparate = letterNumbers.Split(',').Select(l => l.Trim().ToLowerInvariant());

            var letters = (await _client.FetchLetters()).Where(l => letterNumbersSeparate.Contains(l.Number.ToLowerInvariant()));
            return await GenerateFileAndUpdateStatus(letters);
        }

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostExportAllAsync()
    {
        if (!IsAdmin)
        {
            return RedirectToPage("./Index");
        }

        var letters = (await _client.FetchLetters()).Where(l => !l.IsDeleted).ToList();
        var packages = await _client.FetchPackages();

        var exportDate = DateTime.Now;
        var lettersWithoutPackages = letters.Where(l => l.IsAssigned && !packages.Any(p => p.BelongsTo(l))).ToList();
        packages.AddRange(await _client.CreateSinglePackages(lettersWithoutPackages, Gabaryt.C, exportDate));

        var lettersWithPackages = letters.ToDictionary(l => l, l => packages.Where(p => p.BelongsTo(l)));
        var exportedCount = lettersWithPackages.Values.Sum(p => p.Count());

        if (exportedCount == 0)
        {
            TempData["ErrorMessage"] = "Brak paczek do wyeksportowania.";
            return RedirectToPage("./Admin");
        }

        var csvExport = _csvExporter.Export(lettersWithPackages);

        var fileName = $"all_packages_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        var tempPath = Path.Combine(Path.GetTempPath(), fileName);
        await System.IO.File.WriteAllTextAsync(tempPath, csvExport);

        var rowsToMark = lettersWithPackages.Values
            .SelectMany(p => p)
            .Where(p => p.DateExported == null)
            .Select(p => p.RowNumber);
        await _client.UpdatePackagesDateExported(rowsToMark, exportDate);

        TempData["SuccessMessage"] = $"Pomyślnie wyeksportowano {exportedCount} paczek. Utworzono {lettersWithoutPackages.Count} brakujących paczek (gabaryt C). Data eksportu: {exportDate:yyyy-MM-dd HH:mm:ss}. Statusy listów nie zostały zmienione.";
        TempData["DownloadFileName"] = fileName;

        return RedirectToPage("./Admin");
    }

    public async Task<IActionResult> OnPostSendToInPostAsync(string inpostLetterNumbers)
    {
        if (string.IsNullOrWhiteSpace(inpostLetterNumbers))
        {
            return RedirectToPage("./Index");
        }

        if (IsAdmin)
        {
            var letterNumbersSeparate = inpostLetterNumbers.Split(',').Select(l => l.Trim().ToLowerInvariant());
            var letters = (await _client.FetchLetters()).Where(l => letterNumbersSeparate.Contains(l.Number.ToLowerInvariant()));
            
            return await SendPackagesToInPost(letters);
        }

        return RedirectToPage("./Index");
    }

    public async Task<IActionResult> OnPostRemoveImageMetadataAsync()
    {
        if (!IsAdmin)
        {
            return RedirectToPage("./Index");
        }

        var letters = await _client.FetchLetters();
        var images = letters.SelectMany(l => l.ImageIds).Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().ToList();

        var processed = 0;
        var failed = 0;
        foreach (var image in images)
        {
            foreach (var blobName in new[] { image, image + "_thumbnail.jpg" })
            {
                try
                {
                    if (await _blobClient.RemoveMetadata(blobName))
                    {
                        processed++;
                    }
                }
                catch (Exception)
                {
                    failed++;
                }
            }
        }

        TempData["SuccessMessage"] = $"Usunięto metadane z {processed} plików. Błędy: {failed}.";
        return RedirectToPage("./Admin");
    }

    public async Task<IActionResult> OnPostUpdateContentTypeAsync()
    {
        if (IsAdmin)
        {
            var letters = await _client.FetchLetters();
            var images = letters.SelectMany(l => l.ImageIds).Distinct().ToList();

            foreach (var image in images)
            {
                var contentType = ImageHelper.GetContentType(image);

                if (!string.IsNullOrWhiteSpace(contentType))
                {
                    await _blobClient.UpdateContentType(image, contentType);
                }
                else
                {
                    
                }
            }
        }

        return RedirectToPage("./Index");
    }

    private async Task<IActionResult> GenerateFileAndUpdateStatus(IEnumerable<Letter> letters)
    {
        var packages = (await _client.FetchPackages()).Where(p => letters.Any(l => p.BelongsTo(l)));

        var alreadySentPackages = packages.Where(p => p.DateExported != null).ToList();
        var packagesToExport = packages.Where(p => p.DateExported == null).ToList();

        if (!packagesToExport.Any())
        {
            TempData["ErrorMessage"] = "Brak paczek do wyeksportowania. Wszystkie wybrane paczki zostały już wcześniej wyeksportowane.";
            return RedirectToPage("./Admin");
        }

        var lettersWithPackages = letters.ToDictionary(l => l, l => packagesToExport.Where(p => p.BelongsTo(l)));
        var csvExport = _csvExporter.Export(lettersWithPackages);

        // Update letter status
        foreach (var letter in letters)
        {
            var shouldSendAddressedEmail = letter.Status != LetterStatus.ZAADRESOWANE;
            await _client.UpdateStatus(letter.Hash, LetterStatus.ZAADRESOWANE, letter.Uwagi);
            if (shouldSendAddressedEmail)
            {
                await _emailSender.SendPackageAddressed(letter.Hash);
            }
        }

        // Mark packages as exported
        var exportDate = DateTime.Now;
        foreach (var package in packagesToExport)
        {
            await _client.UpdatePackageDateExported(package.RowNumber, exportDate);
        }

        // Save CSV to temp file
        var fileName = $"letters_{DateTime.Now:yyyyMMdd_HHmmss}.csv";
        var tempPath = Path.Combine(Path.GetTempPath(), fileName);
        await System.IO.File.WriteAllTextAsync(tempPath, csvExport);

        // Inform user about already exported packages
        if (alreadySentPackages.Any())
        {
            var excludedLetterNumbers = alreadySentPackages
                .Select(p => p.LetterNumber)
                .Distinct()
                .OrderBy(n => n);
            
            TempData["WarningMessage"] = $"Uwaga: {alreadySentPackages.Count} paczek zostało pominiętych, " +
                                         $"ponieważ były już wcześniej wyeksportowane. " +
                                         $"Numery listów: {string.Join(", ", excludedLetterNumbers)}";
        }

        var exportedCount = packagesToExport.Count;
        TempData["SuccessMessage"] = $"Pomyślnie wyeksportowano {exportedCount} paczek. Data eksportu: {exportDate:yyyy-MM-dd HH:mm:ss}";
        TempData["DownloadFileName"] = fileName;

        return RedirectToPage("./Admin");
    }

    public async Task<IActionResult> SendPackagesToInPost(IEnumerable<Letter> letters)
    {
        if (!IsAdmin)
        {
            return RedirectToPage("./Index");
        }

        var packages = (await _client.FetchPackages()).Where(p => letters.Any(l => p.BelongsTo(l)));

        var lettersWithPackages = letters.ToDictionary(l => l, l => packages.Where(p => p.BelongsTo(l)));

        try
        {
            // Use the new service to create shipment requests
            var shipmentRequests = _shipmentRequestBuilder.CreateShipmentRequests(lettersWithPackages);

            // Send requests to InPost API
            var shipmentResponses = await _inPostApiClient.CreateMultipleShipmentsAsync(shipmentRequests);

            // Update letter status to indicate shipments were created
            foreach (var letter in letters)
            {
                var shouldSendAddressedEmail = letter.Status != LetterStatus.ZAADRESOWANE;
                await _client.UpdateStatus(letter.Hash, LetterStatus.ZAADRESOWANE,
                    $"Utworzono przesyłki InPost: {shipmentResponses.Count} z {shipmentRequests.Count}");
                if (shouldSendAddressedEmail)
                {
                    await _emailSender.SendPackageAddressed(letter.Hash);
                }
            }

            // Return success message with created shipments count
            TempData["SuccessMessage"] = $"Pomyślnie utworzono {shipmentResponses.Count} z {shipmentRequests.Count} przesyłek InPost.";
        }
        catch (Exception ex)
        {
            TempData["ErrorMessage"] = $"Błąd podczas tworzenia przesyłek InPost: {ex.Message}";
        }

        return Page();
    }

    public async Task<IActionResult> OnGetDownloadCsvAsync(string fileName)
    {
        if (!IsAdmin || string.IsNullOrWhiteSpace(fileName))
        {
            return RedirectToPage("./Admin");
        }

        var tempPath = Path.Combine(Path.GetTempPath(), fileName);
        
        if (!System.IO.File.Exists(tempPath))
        {
            TempData["ErrorMessage"] = "Plik CSV nie został znaleziony. Spróbuj ponownie wygenerować eksport.";
            return RedirectToPage("./Admin");
        }

        var fileBytes = await System.IO.File.ReadAllBytesAsync(tempPath);
        
        // Clean up temp file
        try
        {
            System.IO.File.Delete(tempPath);
        }
        catch
        {
            // Ignore cleanup errors
        }

        return File(fileBytes, "text/csv", fileName);
    }
}

