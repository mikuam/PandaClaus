using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;
using PandaClaus.Web.Core;
using PandaClaus.Web.Core.DTOs;
using static Google.Apis.Sheets.v4.SpreadsheetsResource.ValuesResource;

namespace PandaClaus.Web;

public class GoogleSheetsClient
{
    private readonly string _sheetName;
    private readonly string _packageSheetName;
    private readonly string _spreadsheetId;
    private readonly string _googleSheetsCredentials;
    private readonly string _blobUrl;
    private readonly SheetsService _sheetsService;
    private readonly LetterNumerationService _letterNumerationService;
    private readonly ILogger<GoogleSheetsClient> _logger;

    public GoogleSheetsClient(IConfiguration configuration, LetterNumerationService letterNumerationService, ILogger<GoogleSheetsClient> logger)
    {
        _letterNumerationService = letterNumerationService;
        _logger = logger;

        _spreadsheetId = configuration["SpreadsheetId"]!;
        _sheetName = configuration["SheetName"]!;
        _packageSheetName = configuration["PackageSheetName"]!;
        _blobUrl = configuration["BlobUrl"]!;

        _googleSheetsCredentials = configuration["GoogleSheetsCredentials"]!;

        var credential = GetCredentialsFromFile();
        _sheetsService = new SheetsService(new BaseClientService.Initializer()
        {
            HttpClientInitializer = credential,
            ApplicationName = "Panda Claus"
        });
    }

    public async Task<List<Letter>> FetchLetters()
    {
        var range = $"{_sheetName}!A:AE";
        var request = _sheetsService.Spreadsheets.Values.Get(_spreadsheetId, range);
        var response = await request.ExecuteAsync();

        return MapToLetters(response.Values);
    }

    public async Task<Letter?> FetchLetterByHashAsync(string hash)
    {
        var letters = await FetchLetters();
        return letters.FirstOrDefault(l => string.Equals(l.Hash, hash, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<int> FindRowNumberAsync(string hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
            throw new ArgumentException("Letter hash is required.", nameof(hash));

        var request = _sheetsService.Spreadsheets.Values.Get(_spreadsheetId, $"{_sheetName}!A:A");
        var response = await request.ExecuteAsync();
        var values = response.Values ?? new List<IList<object>>();

        for (var i = 1; i < values.Count; i++)
        {
            var row = values[i];
            if (row.Count > 0 && string.Equals(row[0]?.ToString(), hash, StringComparison.OrdinalIgnoreCase))
            {
                return i + 1;
            }
        }

        throw new KeyNotFoundException($"Letter with hash '{hash}' was not found.");
    }

    public async Task<string> AddLetter(Letter letter)
    {
        var letters = await FetchLetters();
        var firstEmptyRow = letters.Count + 2;

        var letterNumber = _letterNumerationService.GetNextLetterNumber(letters, letter);
        var hash = HashGenerator.GenerateHash();
        var range = $"{_sheetName}!B{firstEmptyRow}:AD{firstEmptyRow}";
        var valuesToAdd = new List<object>
        {
            letterNumber,
            letter.ParentName,
            letter.ParentSurname,
            letter.PhoneNumber,
            letter.Email,
            letter.Street,
            letter.HouseNumber,
            letter.ApartmentNumber,
            letter.City,
            letter.PostalCode,
            letter.PaczkomatCode,
            letter.ChildName,
            letter.ChildAge,
            letter.Description,
            letter.Presents,
            string.Join(",", letter.ImageUrls),
            letter.Added.ToString("yyyy-MM-dd HH:mm:ss"),
            letter.IsDeleted ? "tak" : "nie",
            letter.IsVisible ? "tak" : "nie",
            "nie",
            null!, null!, null!, null!, null!, null!, null!, // V:AB: Sheets skips null cells
            letter.DeceasedRelation, // AC
            $"'{letter.LossTime}" // AD: literal text under USER_ENTERED
        };
        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { valuesToAdd }
        };

        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await updateRequest.ExecuteAsync();

        var hashRange = $"{_sheetName}!A{firstEmptyRow}:A{firstEmptyRow}";
        var hashValueRange = new ValueRange
        {
            Values = new List<IList<object>> { new List<object> { hash } }
        };
        var hashUpdateRequest = _sheetsService.Spreadsheets.Values.Update(hashValueRange, _spreadsheetId, hashRange);
        hashUpdateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await hashUpdateRequest.ExecuteAsync();

        return hash;
    }

    private List<Letter> MapToLetters(IList<IList<object>> values)
    {
        var letters = new List<Letter>();
        var rowNumber = 1;

        foreach (var row in values.Skip(1))
        {
            rowNumber++;

            if (row.Count < 14)
                continue;

            try
            {
                var letter = MapLetter(rowNumber, row);
                letters.Add(letter);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error mapping letter at row {RowNumber}. Row has {ColumnCount} columns. Skipping this row.", 
                    rowNumber, row.Count);
            }

        }

        return letters;
    }

    private Letter MapLetter(int rowNumber, IList<object> row)
    {
        try
        {
            var imageIdsString = GetCellOrEmptyString(row, 16);
            var imageIds = string.IsNullOrWhiteSpace(imageIdsString)
                ? new List<string>()
                : imageIdsString.Split(',').ToList();

            // Filter out deleted images for thumbnails only (those ending with "_delete")
            var activeImageIds = imageIds.Where(id => !id.EndsWith("_delete")).ToList();

            var letter = new Letter
            {
                Hash = GetCellOrEmptyString(row, 0),
                Number = GetCellOrEmptyString(row, 1),
                ParentName = GetCellOrEmptyString(row, 2),
                ParentSurname = GetCellOrEmptyString(row, 3),
                PhoneNumber = GetCellOrEmptyString(row, 4),
                Email = GetCellOrEmptyString(row, 5),
                Street = GetCellOrEmptyString(row, 6),
                HouseNumber = GetCellOrEmptyString(row, 7),
                ApartmentNumber = GetCellOrEmptyString(row, 8),
                City = GetCellOrEmptyString(row, 9),
                PostalCode = GetCellOrEmptyString(row, 10),
                PaczkomatCode = GetCellOrEmptyString(row, 11),
                ChildName = GetCellOrEmptyString(row, 12),
                ChildAge = string.IsNullOrWhiteSpace(GetCellOrEmptyString(row, 13)) ? 0 : int.Parse(GetCellOrEmptyString(row, 13)),
                Description = GetCellOrEmptyString(row, 14),
                Presents = GetCellOrEmptyString(row, 15),
                ImageIds = imageIds,  // Keep all image IDs (including deleted ones)
                ImageUrls = imageIds.Select(id => $"{_blobUrl}/{id.Replace("_delete", "")}").ToList(),  // All images (URLs without _delete suffix)
                ImageThumbnailId = activeImageIds.Count > 0 ? activeImageIds.First() : string.Empty,
                ImageThumbnailUrl = activeImageIds.Count > 0
                    ? $"{_blobUrl}/{activeImageIds.First()}_thumbnail.jpg"
                    : string.Empty,
                Added = string.IsNullOrWhiteSpace(GetCellOrEmptyString(row, 17)) ? DateTime.MinValue : DateTime.Parse(GetCellOrEmptyString(row, 17)),
                IsDeleted = string.Equals(GetCellOrEmptyString(row, 18), "tak", StringComparison.OrdinalIgnoreCase), // "tak" or "nie"
                IsVisible = string.Equals(GetCellOrEmptyString(row, 19), "tak", StringComparison.OrdinalIgnoreCase), // "tak" or "nie"
                IsAssigned = string.Equals(GetCellOrEmptyString(row, 20), "tak", StringComparison.OrdinalIgnoreCase), // "tak" or "nie"

                // optional cells
                AssignedTo = GetCellOrEmptyString(row, 21),
                AssignedToCompanyName = GetCellOrEmptyString(row, 22),
                AssignedToEmail = GetCellOrEmptyString(row, 23),
                AssignedToPhone = GetCellOrEmptyString(row, 24),
                AssignedToInfo = GetCellOrEmptyString(row, 25),
                Uwagi = GetCellOrEmptyString(row, 26),
                Status = string.IsNullOrWhiteSpace(GetCellOrEmptyString(row, 27)) ? LetterStatus.NIE_WIADOMO : Enum.Parse<LetterStatus>(GetCellOrEmptyString(row, 27), true),
                DeceasedRelation = GetCellOrEmptyString(row, 28),
                LossTime = GetCellOrEmptyString(row, 29)
            };

            letter.Data = LetterData.Parse(GetCellOrEmptyString(row, 30));
            letter.SupportImageUrls = letter.Data.SupportImageIds.Select(id => $"{_blobUrl}/{id}").ToList();

            return letter;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in MapLetter for row {RowNumber}. Row has {ColumnCount} columns.", 
                rowNumber, row.Count);
            throw;
        }
    }

    private static string GetCellOrEmptyString(IList<object> row, int index)
    {
        if (row.Count >= index + 1)
        {
            return row[index].ToString()!;
        }

        return string.Empty;
    }

    private GoogleCredential GetCredentialsFromFile()
    {
        var data = Convert.FromBase64String(_googleSheetsCredentials);
        var credentialsJson = System.Text.Encoding.UTF8.GetString(data);
        
        return GoogleCredential.FromJson(credentialsJson).CreateScoped(SheetsService.Scope.Spreadsheets);
    }

    public async Task AssignLetterAsync(LetterAssignment assignment)
    {
        var rowNumber = await FindRowNumberAsync(assignment.Hash);
        var range = $"{_sheetName}!U{rowNumber}:Z{rowNumber}";

        var valuesToUpdate = new List<object>
        {
            "tak",
            assignment.Name,
            assignment.CompanyName,
            assignment.Email,
            assignment.PhoneNumber,
            assignment.Info
        };
        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { valuesToUpdate }
        };
        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await updateRequest.ExecuteAsync();
    }

    internal async Task UpdateImageIds(string hash, IEnumerable<string> imageIds)
    {
        var rowNumber = await FindRowNumberAsync(hash);
        var range = $"{_sheetName}!Q{rowNumber}:Q{rowNumber}";

        var valuesToUpdate = new List<object> { string.Join(",", imageIds) };

        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { valuesToUpdate }
        };
        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await updateRequest.ExecuteAsync();
    }

    public async Task UpdateLetterData(string hash, LetterData data)
    {
        var rowNumber = await FindRowNumberAsync(hash);
        var range = $"{_sheetName}!AE{rowNumber}:AE{rowNumber}";

        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { new List<object> { data.ToJson() } }
        };
        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.RAW;
        await updateRequest.ExecuteAsync();
    }

    public async Task UpdateStatus(string hash, LetterStatus status, string uwagi)
    {
        var rowNumber = await FindRowNumberAsync(hash);
        var range = $"{_sheetName}!AA{rowNumber}:AB{rowNumber}";

        var valuesToUpdate = new List<object>
        {
            uwagi,
            status.ToString()
        };
        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { valuesToUpdate }
        };
        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await updateRequest.ExecuteAsync();
    }

    public async Task UpdateLetterDetailsWithChild(string hash, string childName, int childAge, string description, string presents, string uwagi)
    {
        var rowNumber = await FindRowNumberAsync(hash);
        var range = $"{_sheetName}!M{rowNumber}:P{rowNumber}";

        var valuesToUpdate = new List<object>
        {
            childName,
            childAge,
            description,
            presents
        };
        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { valuesToUpdate }
        };
        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await updateRequest.ExecuteAsync();

        // Update Uwagi separately
        var uwagiRange = $"{_sheetName}!AA{rowNumber}:AA{rowNumber}";
        var uwagiValueRange = new ValueRange
        {
            Values = new List<IList<object>> { new List<object> { uwagi } }
        };
        var uwagiUpdateRequest = _sheetsService.Spreadsheets.Values.Update(uwagiValueRange, _spreadsheetId, uwagiRange);
        uwagiUpdateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await uwagiUpdateRequest.ExecuteAsync();
    }

    public async Task UpdateIsDeleted(string hash, bool isDeleted)
    {
        var rowNumber = await FindRowNumberAsync(hash);
        var range = $"{_sheetName}!S{rowNumber}:S{rowNumber}";

        var valuesToUpdate = new List<object>
        {
            isDeleted
        };
        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { valuesToUpdate }
        };
        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await updateRequest.ExecuteAsync();
    }

    public async Task CreatePackages(Letter letter, IEnumerable<Gabaryt> sizes)
    {
        var letterNumber = letter.Number;
        var packages = await FetchPackages();

        // Find existing packages for this letter
        var existingPackages = packages.Where(p => p.BelongsTo(letter)).OrderBy(p => p.PackageNumber).ToList();
        
        var sizesList = sizes.ToList();
        var packageIndex = 0;

        foreach (var size in sizesList)
        {
            packageIndex++;
            int rowNumber;
            
            // Check if we're updating an existing package or creating a new one
            if (packageIndex <= existingPackages.Count)
            {
                // Update existing package
                rowNumber = existingPackages[packageIndex - 1].RowNumber;
            }
            else
            {
                // Create new package at the end
                rowNumber = packages.Count + 2 + (packageIndex - existingPackages.Count - 1);
            }

            var range = $"{_packageSheetName}!A{rowNumber}:G{rowNumber}";

            var valuesToUpdate = new List<object>
            {
                letter.Hash,
                letterNumber,
                packageIndex,
                sizesList.Count,
                size.ToString(),
                $"Panda{DateTime.Now.Year}-{letterNumber}-{packageIndex}",
                string.Empty  // Clear DateExported when updating
            };
            var valueRange = new ValueRange
            {
                Values = new List<IList<object>> { valuesToUpdate }
            };
            var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
            updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
            await updateRequest.ExecuteAsync();
        }
    }

    public async Task<List<Package>> CreateSinglePackages(IEnumerable<Letter> letters, Gabaryt size, DateTime? dateExported = null)
    {
        var packages = letters.Select(l => new Package
        {
            LetterHash = l.Hash,
            LetterNumber = l.Number,
            PackageNumber = 1,
            TotalPackages = 1,
            Size = size,
            PackageId = $"Panda{DateTime.Now.Year}-{l.Number}-1",
            DateExported = dateExported
        }).ToList();

        if (packages.Count == 0)
        {
            return packages;
        }

        var valueRange = new ValueRange
        {
            Values = packages
                .Select(p => (IList<object>)new List<object>
                {
                    p.LetterHash,
                    p.LetterNumber,
                    p.PackageNumber,
                    p.TotalPackages,
                    p.Size.ToString(),
                    p.PackageId,
                    p.DateExported?.ToString("yyyy-MM-dd HH:mm:ss") ?? string.Empty
                })
                .ToList()
        };
        var appendRequest = _sheetsService.Spreadsheets.Values.Append(valueRange, _spreadsheetId, $"{_packageSheetName}!A:G");
        appendRequest.ValueInputOption = AppendRequest.ValueInputOptionEnum.USERENTERED;
        await appendRequest.ExecuteAsync();

        return packages;
    }

    public async Task<List<Package>> FetchPackages()
    {
        var range = $"{_packageSheetName}!A:G";
        var request = _sheetsService.Spreadsheets.Values.Get(_spreadsheetId, range);
        var response = await request.ExecuteAsync();
        return MapToPackages(response.Values);
    }

    public async Task UpdatePackageDateExported(int rowNumber, DateTime dateExported)
    {
        var range = $"{_packageSheetName}!G{rowNumber}:G{rowNumber}";

        var valuesToUpdate = new List<object>
        {
            dateExported.ToString("yyyy-MM-dd HH:mm:ss")
        };
        var valueRange = new ValueRange
        {
            Values = new List<IList<object>> { valuesToUpdate }
        };
        var updateRequest = _sheetsService.Spreadsheets.Values.Update(valueRange, _spreadsheetId, range);
        updateRequest.ValueInputOption = UpdateRequest.ValueInputOptionEnum.USERENTERED;
        await updateRequest.ExecuteAsync();
    }

    public async Task UpdatePackagesDateExported(IEnumerable<int> rowNumbers, DateTime dateExported)
    {
        var value = dateExported.ToString("yyyy-MM-dd HH:mm:ss");
        var data = rowNumbers
            .Select(rowNumber => new ValueRange
            {
                Range = $"{_packageSheetName}!G{rowNumber}:G{rowNumber}",
                Values = new List<IList<object>> { new List<object> { value } }
            })
            .ToList();

        if (data.Count == 0)
        {
            return;
        }

        var batchRequest = new BatchUpdateValuesRequest
        {
            ValueInputOption = "USER_ENTERED",
            Data = data
        };
        await _sheetsService.Spreadsheets.Values.BatchUpdate(batchRequest, _spreadsheetId).ExecuteAsync();
    }

    private List<Package> MapToPackages(IList<IList<object>> values)
    {
        var packages = new List<Package>();
        var rowNumber = 1;
        foreach (var row in values.Skip(1))
        {
            rowNumber++;
            if (row.Count < 6)
                continue;

            var package = new Package
            {
                RowNumber = rowNumber,
                LetterHash = row[0].ToString() ?? string.Empty,
                LetterNumber = row[1].ToString() ?? string.Empty,
                PackageNumber = string.IsNullOrWhiteSpace(row[2].ToString()) ? 0 : int.Parse(row[2].ToString()!),
                TotalPackages = string.IsNullOrWhiteSpace(row[3].ToString()) ? 0 : int.Parse(row[3].ToString()!),
                Size = string.IsNullOrWhiteSpace(row[4].ToString()) ? Gabaryt.A : Enum.Parse<Gabaryt>(row[4].ToString()!, true),
                PackageId = string.IsNullOrWhiteSpace(row[5].ToString()) ? string.Empty : row[5].ToString()!,
                DateExported = row.Count > 6 && !string.IsNullOrWhiteSpace(row[6].ToString())
                    ? DateTime.Parse(row[6].ToString()!)
                    : null
            };

            packages.Add(package);
        }
        return packages;
    }
}