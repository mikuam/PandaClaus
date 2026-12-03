using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PandaClaus.Web.Core;

namespace PandaClaus.Web.Pages;
public class StatusUpdateModel : BasePageModel
{
    private readonly GoogleSheetsClient _client;
    private readonly EmailSender _emailSender;
    private readonly BlobClient _blobClient;

    [BindProperty]
    public Letter Letter { get; set; }

    [BindProperty]
    public List<Gabaryt> PackageSizes { get; set; } = new();

    [BindProperty]
    public List<IFormFile> SupportImages { get; set; } = new();

    [BindProperty]
    public List<string> RemoveSupportImageIds { get; set; } = new();

    public StatusUpdateModel(GoogleSheetsClient client, EmailSender emailSender, BlobClient blobClient)
    {
        _emailSender = emailSender;
        _client = client;
        _blobClient = blobClient;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!IsAdmin) return RedirectToPage("./Index");

        var hash = Request.Query["hash"].ToString();
        if (!string.IsNullOrWhiteSpace(hash))
        {
            Letter = await _client.FetchLetterByHashAsync(hash);
            if (Letter != null)
            {
                PackageSizes = (await _client.FetchPackages())
                    .Where(p => p.BelongsTo(Letter))
                    .OrderBy(p => p.PackageNumber)
                    .Select(p => p.Size)
                    .ToList();
            }
        }
        return Page();
    }

    public async Task<IActionResult> OnPostSetLetterNumberAsync()
    {
        if (!IsAdmin) return RedirectToPage("./Index");
        var letterNumber = Request.Form["letterNumber"].ToString();
        var allLetters = await _client.FetchLetters();
        var letter = allLetters.FirstOrDefault(l => l.Number.Equals(letterNumber, StringComparison.CurrentCultureIgnoreCase));

        if (letter == null)
        {
            return RedirectToPage("./StatusUpdate");
        }

        Letter = letter;

        return RedirectToPage("./StatusUpdate", new { hash = letter.Hash });
    }

    public async Task<IActionResult> OnPostSetStatusAsync()
    {
        if (!IsAdmin) return RedirectToPage("./Index");
        var hash = Request.Form["hash"].ToString();
        if (string.IsNullOrWhiteSpace(hash) ||
            !Enum.TryParse<LetterStatus>(Request.Query["status"].ToString(), out var status) ||
            !Enum.IsDefined(status))
            return BadRequest();

        Letter = await _client.FetchLetterByHashAsync(hash);
        if (Letter == null) return NotFound();
        var uwagi = Request.Form["uwagi"].ToString();
        var packages = GetPackageSizes();
        var previousStatus = Letter.Status;
        await _client.UpdateStatus(hash, status, uwagi);
        if (status == LetterStatus.DOSTARCZONE)
        {
            await _emailSender.SendPackageReceived(hash);
        }

        if (status == LetterStatus.ZAADRESOWANE && previousStatus != LetterStatus.ZAADRESOWANE)
        {
            await _emailSender.SendPackageAddressed(hash);
        }

        if (packages.Count > 0)
        {
            await _client.CreatePackages(Letter, packages);
        }

        await UpdateSupportImages(hash);

        return RedirectToPage("./StatusUpdate", new { hash, message = "Status zaktualizowany pomyślnie" });
    }

    private async Task UpdateSupportImages(string hash)
    {
        var newImages = SupportImages.Where(f => f.Length > 0).ToList();
        if (newImages.Count == 0 && RemoveSupportImageIds.Count == 0)
            return;

        var data = Letter.Data;
        data.SupportImageIds.RemoveAll(RemoveSupportImageIds.Contains);
        if (newImages.Count > 0)
        {
            data.SupportImageIds.AddRange(await _blobClient.UploadPhotos(newImages));
        }

        await _client.UpdateLetterData(hash, data);
    }

    private List<Gabaryt> GetPackageSizes()
    {
        return Request.Form[nameof(PackageSizes)]
            .Select(v => Enum.TryParse<Gabaryt>(v, out var size) ? size : Gabaryt.None)
            .Where(p => p != Gabaryt.None)
            .ToList();
    }
}