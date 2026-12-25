using System.Net;
using System.Net.Http;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Glamourer.Designs;
using Glamourer.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Luna;
using Penumbra.GameData.Enums;
using Penumbra.GameData.Structs;
using Stain = Lumina.Excel.Sheets.Stain;

namespace Glamourer.Interop.EorzeaCollection;

/// <summary> An error during an import from Eorzea Collection with a message intended for the user. </summary>
public sealed class EorzeaCollectionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary> Creates designs from glamours published on Eorzea Collection. </summary>
public sealed class EorzeaCollectionImporter : IScopedService, IDisposable
{
    /// <summary> The gear obtained from a glamour. Slots not contained in the glamour are not applied. </summary>
    public readonly record struct Result(DesignData Data, EquipFlag Equip, BonusItemFlag Bonus, int Count);

    private readonly CustomizeService        _customize;
    private readonly ItemManager             _items;
    private readonly IDataManager            _gameData;
    private readonly HttpClient              _client;
    private readonly CancellationTokenSource _cancel = new();

    public EorzeaCollectionImporter(CustomizeService customize, ItemManager items, IDataManager gameData)
    {
        _customize = customize;
        _items     = items;
        _gameData  = gameData;
        _client = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout                      = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd($"Glamourer/{typeof(EorzeaCollectionImporter).Assembly.GetName().Version}");
        _client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        _client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _client.Dispose();
        _cancel.Dispose();
    }

    /// <summary> Download the page of a glamour and obtain its gear in the background. </summary>
    /// <param name="url"> The address as obtained from <see cref="EorzeaCollectionPage.TryParseUrl"/>. </param>
    /// <exception cref="EorzeaCollectionException"> Thrown if the page can not be obtained or does not contain any gear. </exception>
    public Task<Result> ImportUrl(Uri url)
    {
        var token = _cancel.Token;
        return Task.Run(async () => ParsePage(await Download(url, token).ConfigureAwait(false), token), token);
    }

    /// <summary> Obtain the gear from the already copied text or source of a page in the background. </summary>
    /// <param name="page"> The content of the page. </param>
    /// <exception cref="EorzeaCollectionException"> Thrown if the page does not contain any gear. </exception>
    public Task<Result> ImportPage(string page)
    {
        var token = _cancel.Token;
        return Task.Run(() => ParsePage(page, token), token);
    }

    /// <summary> Create a design that only applies the gear contained in the glamour. </summary>
    public DesignBase CreateDesign(in Result result)
    {
        var design = new DesignBase(_customize, result.Data, result.Equip, 0, result.Bonus);
        design.Application.Crest = 0;
        return design;
    }

    private async Task<string> Download(Uri url, CancellationToken token)
    {
        try
        {
            using var response = await _client.GetAsync(url, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);

            Glamourer.Log.Debug($"[EorzeaCollection] Requesting {url} returned status {(int)response.StatusCode}.");
            throw new EorzeaCollectionException(response.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Gone => "This glamour does not exist on Eorzea Collection.",
                HttpStatusCode.Forbidden or HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests =>
                    "Eorzea Collection did not allow Glamourer to load this page. "
                  + "Open the link in your browser, copy the entire page (Control + A, then Control + C) and use this button again.",
                _ => $"Eorzea Collection could not provide this glamour (Error {(int)response.StatusCode}).",
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !token.IsCancellationRequested)
        {
            throw new EorzeaCollectionException("Could not connect to Eorzea Collection.", ex);
        }
    }

    private Result ParsePage(string page, CancellationToken token)
    {
        var lines  = EorzeaCollectionPage.GetLines(page);
        var names  = lines.Select(l => l.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pieces = EorzeaCollectionGear.Find(lines, FindItems(names, token), FindStains(names, token));

        var           data  = new DesignData();
        EquipFlag     equip = 0;
        BonusItemFlag bonus = 0;
        var           count = 0;
        data.SetDefaultEquipment(_items);
        foreach (var (item, stains) in pieces)
        {
            if (item.Type is FullEquipType.Glasses)
            {
                if (bonus.HasFlag(BonusItemFlag.Glasses))
                    continue;

                data.SetBonusItem(BonusItemFlag.Glasses, item);
                bonus |= BonusItemFlag.Glasses;
                ++count;
                continue;
            }

            var slot = item.Type.ToSlot();
            if (slot is EquipSlot.RFinger && equip.HasFlag(EquipFlag.RFinger))
                slot = EquipSlot.LFinger;
            if (equip.HasFlag(slot.ToFlag()))
                continue;

            SetItem(ref data, ref equip, slot, item, stains);
            ++count;
            if (slot is not EquipSlot.MainHand || equip.HasFlag(EquipFlag.Offhand))
                continue;

            // Weapons consisting of two parts are only a single item, while shields are separate items and thus only applied if they are listed.
            var offhand = _items.GetDefaultOffhand(item);
            if (offhand.Type.IsOffhandType())
                SetItem(ref data, ref equip, EquipSlot.OffHand, offhand, stains);
            else
                data.SetItem(EquipSlot.OffHand, offhand);
        }

        return count > 0
            ? new Result(data, equip, bonus, count)
            : throw new EorzeaCollectionException("Could not find any known items in this glamour.");
    }

    private static void SetItem(ref DesignData data, ref EquipFlag flags, EquipSlot slot, in EquipItem item, StainIds stains)
    {
        data.SetItem(slot, item);
        data.SetStain(slot, stains);
        flags |= slot.ToFlag() | slot.ToStainFlag();
    }

    /// <summary> Find all pieces of gear with one of the given names. </summary>
    private Dictionary<string, EquipItem> FindItems(HashSet<string> names, CancellationToken token)
    {
        var ret = new Dictionary<string, EquipItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in GetSheets<Item>())
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in sheet.Where(r => r.EquipSlotCategory.RowId is not 0))
            {
                var name = EorzeaCollectionPage.Normalize(row.Name.ExtractText());
                if (names.Contains(name) && _items.ItemData.TryGetValue(row.RowId, EquipSlot.MainHand, out var item))
                    ret.TryAdd(name, item);
            }
        }

        foreach (var row in GetSheets<Glasses>().SelectMany(s => s))
        {
            var name = EorzeaCollectionPage.Normalize(row.Name.ExtractText());
            if (names.Contains(name) && _items.DictBonusItems.TryGetValue((ushort)row.RowId, out var item))
                ret.TryAdd(name, item);
        }

        return ret;
    }

    /// <summary> Find all dyes with one of the given names. </summary>
    private Dictionary<string, StainId> FindStains(HashSet<string> names, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ret = new Dictionary<string, StainId>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in GetSheets<Stain>().SelectMany(s => s))
        {
            var name = EorzeaCollectionPage.Normalize(row.Name.ExtractText());
            var id   = (StainId)(byte)row.RowId;
            if (names.Contains(name) && _items.Stains.ContainsKey(id))
                ret.TryAdd(name, id);
        }

        return ret;
    }

    /// <summary> Glamours are generally displayed in English, but the website and copied pages can use other languages than the client. </summary>
    private IEnumerable<ExcelSheet<T>> GetSheets<T>() where T : struct, IExcelRow<T>
    {
        ReadOnlySpan<ClientLanguage> languages =
            [ClientLanguage.English, _gameData.Language, ClientLanguage.German, ClientLanguage.French, ClientLanguage.Japanese];
        var ret = new List<ExcelSheet<T>>(languages.Length);
        foreach (var language in languages)
        {
            try
            {
                var sheet = _gameData.GetExcelSheet<T>(language);
                if (ret.All(s => s.Language != sheet.Language))
                    ret.Add(sheet);
            }
            catch (Exception ex)
            {
                // Not all languages are available in all regions.
                Glamourer.Log.Debug($"[EorzeaCollection] Could not load {typeof(T).Name} for {language}: {ex.Message}");
            }
        }

        return ret;
    }
}
