using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Homey.Contracts;

namespace Homey.Web.Api;

/// <summary>An Api refusal with a message that is safe and useful to show on the page.</summary>
public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Everything the pages and actions need from Homey.Api.</summary>
public interface IHomeyApi
{
    /// <summary>True when the Api answers its health check. Never throws.</summary>
    Task<bool> IsHealthyAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MemberDto>> MembersAsync(CancellationToken ct = default);
    /// <summary>The buyer whose sign-in email this is, or null when it is not on the list.</summary>
    Task<MemberDto?> MemberByEmailAsync(string email, CancellationToken ct = default);
    Task<HomeListDto> HomesAsync(string view, string? sort = null, string? dir = null, string? size = null, CancellationToken ct = default);
    Task<HomeDetailDto?> HomeAsync(int id, CancellationToken ct = default);
    Task<ChangeFeedDto> ChangesAsync(int days, CancellationToken ct = default);
    Task<CostAssumptionsDto> AssumptionsAsync(CancellationToken ct = default);
    Task SaveAssumptionsAsync(CostAssumptionsDto dto, CancellationToken ct = default);
    Task SaveAssessmentAsync(int id, AssessmentUpdateDto dto, CancellationToken ct = default);
    Task SaveNicknameAsync(int id, NicknameUpdateDto dto, CancellationToken ct = default);
    Task ChangeStageAsync(int id, StageChangeDto dto, CancellationToken ct = default);
    Task<RelistResultDto> MergeRelistAsync(int id, int otherId, CancellationToken ct = default);
    Task DismissRelistAsync(int id, int otherId, CancellationToken ct = default);
    Task<AddHomeResultDto> AddHomeAsync(string? input, CancellationToken ct = default);
    /// <summary>Moves several homes to one stage at once.</summary>
    Task<BulkStageResultDto> BulkStageAsync(BulkStageDto dto, CancellationToken ct = default);
    Task SaveRankingAsync(RankingDto dto, CancellationToken ct = default);
    Task<TourListDto> ToursAsync(CancellationToken ct = default);
    Task RequestTourAsync(int homeId, TourRequestDto dto, CancellationToken ct = default);
    Task SetTourDateAsync(int tourId, TourDateDto dto, CancellationToken ct = default);
    Task CancelTourAsync(int tourId, CancellationToken ct = default);
    /// <summary>Every dated, confirmed or finished tour of any age: what the tour-day sheet is built from.</summary>
    Task<TourSheetDto> TourSheetAsync(CancellationToken ct = default);
    /// <summary>Saves the order of one day's stops on the tour-day sheet (the first id is stop 1).</summary>
    Task SaveTourOrderAsync(IReadOnlyList<int> tourIds, CancellationToken ct = default);
    Task CompleteTourAsync(int tourId, TourCompleteDto dto, CancellationToken ct = default);
    Task<SyncRunDto> SyncAsync(CancellationToken ct = default);
    Task<byte[]> ExportCsvAsync(CancellationToken ct = default);
    /// <summary>Where to send the buyer to see the home on OneHome's website (it carries the agent's key; use it once). Throws when there is none.</summary>
    Task<string> OneHomeLinkAsync(int homeId, CancellationToken ct = default);
    /// <summary>The home as one HTML file with all its photos. Throws with the reason when it cannot be made.</summary>
    Task<(byte[] Bytes, string FileName)> SavedPageAsync(int homeId, bool photosOnly = false, CancellationToken ct = default);
    /// <summary>The saved first photo of a home, or null when it has none.</summary>
    Task<(byte[] Bytes, string ContentType)?> PhotoAsync(int homeId, CancellationToken ct = default);
}

public sealed class HomeyApiClient(HttpClient http) : IHomeyApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<bool> IsHealthyAsync(CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var response = await http.GetAsync("health", timeout.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<MemberDto>> MembersAsync(CancellationToken ct = default) =>
        await GetAsync<List<MemberDto>>("api/members", ct) ?? [];

    public async Task<MemberDto?> MemberByEmailAsync(string email, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/members/by-email?email={Uri.EscapeDataString(email)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<MemberDto>(Json, ct);
    }

    public async Task<HomeListDto> HomesAsync(string view, string? sort = null, string? dir = null, string? size = null, CancellationToken ct = default) =>
        await GetAsync<HomeListDto>($"api/homes?view={Uri.EscapeDataString(view)}" + (string.IsNullOrEmpty(sort) ? "" : $"&sort={Uri.EscapeDataString(sort)}&dir={Uri.EscapeDataString(dir ?? "")}" + (string.IsNullOrEmpty(size) ? "" : $"&size={Uri.EscapeDataString(size)}")), ct) ?? throw new ApiException(502, "The Api returned nothing.");

    public async Task<HomeDetailDto?> HomeAsync(int id, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/homes/{id}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<HomeDetailDto>(Json, ct);
    }

    public async Task<ChangeFeedDto> ChangesAsync(int days, CancellationToken ct = default) =>
        await GetAsync<ChangeFeedDto>($"api/changes?days={days}", ct) ?? throw new ApiException(502, "The Api returned nothing.");

    public async Task<CostAssumptionsDto> AssumptionsAsync(CancellationToken ct = default) =>
        await GetAsync<CostAssumptionsDto>("api/assumptions", ct) ?? throw new ApiException(502, "The Api returned nothing.");

    public Task SaveAssumptionsAsync(CostAssumptionsDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Put, "api/assumptions", dto, ct);

    public Task SaveAssessmentAsync(int id, AssessmentUpdateDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Put, $"api/homes/{id}/assessment", dto, ct);

    public Task SaveNicknameAsync(int id, NicknameUpdateDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Put, $"api/homes/{id}/nickname", dto, ct);

    public Task ChangeStageAsync(int id, StageChangeDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Post, $"api/homes/{id}/stage", dto, ct);

    public Task SaveRankingAsync(RankingDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Put, "api/ranking", dto, ct);

    public async Task<TourListDto> ToursAsync(CancellationToken ct = default) =>
        await GetAsync<TourListDto>("api/tours", ct) ?? throw new ApiException(502, "The Api returned nothing.");

    public Task RequestTourAsync(int homeId, TourRequestDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Post, $"api/homes/{homeId}/tour", dto, ct);

    public Task SetTourDateAsync(int tourId, TourDateDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Put, $"api/tours/{tourId}/date", dto, ct);

    public async Task<TourSheetDto> TourSheetAsync(CancellationToken ct = default) =>
        await GetAsync<TourSheetDto>("api/tours/sheet", ct) ?? throw new ApiException(502, "The Api returned nothing.");

    public Task SaveTourOrderAsync(IReadOnlyList<int> tourIds, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "api/tours/order", new TourOrderDto(tourIds), ct);

    public Task CancelTourAsync(int tourId, CancellationToken ct = default) => SendAsync(HttpMethod.Post, $"api/tours/{tourId}/cancel", new { }, ct);

    public Task CompleteTourAsync(int tourId, TourCompleteDto dto, CancellationToken ct = default) => SendAsync(HttpMethod.Post, $"api/tours/{tourId}/complete", dto, ct);

    public async Task<RelistResultDto> MergeRelistAsync(int id, int otherId, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync($"api/homes/{id}/relist/merge", new RelistAnswerDto(otherId), Json, ct);
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<RelistResultDto>(Json, ct) ?? throw new ApiException(502, "The Api returned nothing.");
    }

    public Task DismissRelistAsync(int id, int otherId, CancellationToken ct = default) => SendAsync(HttpMethod.Post, $"api/homes/{id}/relist/not-same", new RelistAnswerDto(otherId), ct);

    public async Task<BulkStageResultDto> BulkStageAsync(BulkStageDto dto, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/homes/stage", dto, Json, ct);
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<BulkStageResultDto>(Json, ct) ?? throw new ApiException(502, "The Api returned nothing.");
    }

    public async Task<AddHomeResultDto> AddHomeAsync(string? input, CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/homes/add", new AddHomeDto(input), Json, ct);
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<AddHomeResultDto>(Json, ct) ?? throw new ApiException(502, "The Api returned nothing.");
    }

    public async Task<SyncRunDto> SyncAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsJsonAsync("api/sync", new { }, Json, ct);
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<SyncRunDto>(Json, ct) ?? throw new ApiException(502, "The Api returned nothing.");
    }

    public async Task<byte[]> ExportCsvAsync(CancellationToken ct = default)
    {
        using var response = await http.GetAsync("api/export/homes.csv", ct);
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<string> OneHomeLinkAsync(int homeId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/homes/{homeId}/onehome-link", ct);
        await EnsureOkAsync(response, ct);
        var link = await response.Content.ReadFromJsonAsync<OneHomeLinkDto>(Json, ct);
        return link?.Url ?? throw new ApiException(502, "The Api returned nothing.");
    }

    public async Task<(byte[] Bytes, string FileName)> SavedPageAsync(int homeId, bool photosOnly = false, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/homes/{homeId}/page" + (photosOnly ? "?photosOnly=true" : ""), ct);
        await EnsureOkAsync(response, ct);
        var name = response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "home.html";
        return (await response.Content.ReadAsByteArrayAsync(ct), name);
    }

    public async Task<(byte[] Bytes, string ContentType)?> PhotoAsync(int homeId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/homes/{homeId}/photo", ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureOkAsync(response, ct);
        return (await response.Content.ReadAsByteArrayAsync(ct), response.Content.Headers.ContentType?.MediaType ?? "image/jpeg");
    }

    private async Task<T?> GetAsync<T>(string url, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, ct);
        await EnsureOkAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct);
    }

    private async Task SendAsync<T>(HttpMethod method, string url, T body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body, options: Json) };
        using var response = await http.SendAsync(request, ct);
        await EnsureOkAsync(response, ct);
    }

    /// <summary>Turns a failed response into an ApiException carrying the Api's own message when it sent one.</summary>
    private static async Task EnsureOkAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string? message = null;
        try { message = (await response.Content.ReadFromJsonAsync<ApiErrorDto>(Json, ct))?.Message; }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }
        throw new ApiException((int)response.StatusCode, message ?? response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "You are not signed in.",
            HttpStatusCode.ServiceUnavailable => "Homey is not ready yet.",
            _ => $"Something went wrong ({(int)response.StatusCode}).",
        });
    }
}

/// <summary>Adds the service key and the signed-in buyer's id to every call to the Api.</summary>
public sealed class ApiHeadersHandler(IHttpContextAccessor accessor, ApiClientOptions options) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(options.ServiceKey)) request.Headers.TryAddWithoutValidation("X-Homey-Key", options.ServiceKey);
        var member = accessor.HttpContext?.User.FindFirst(Auth.MemberIdClaim)?.Value;
        if (!string.IsNullOrEmpty(member)) request.Headers.TryAddWithoutValidation("X-Homey-Member", member);
        return base.SendAsync(request, ct);
    }
}

public sealed class ApiClientOptions
{
    public string BaseUrl { get; set; } = "";
    public string ServiceKey { get; set; } = "";
}
