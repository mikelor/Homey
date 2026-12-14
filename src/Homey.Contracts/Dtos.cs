namespace Homey.Contracts;

// Shapes exchanged between Homey.Web and Homey.Api. Stage, availability and rating values are snake_case text.

public sealed record SyncStatusDto(string? Status, DateTimeOffset? LastRunAt, string? Message, int HomesLinked, bool NeedsAttention);

public sealed record HomeCardDto(
    int Id,
    string DisplayName,
    string? Nickname,
    string? Address,
    string MlsNumber,
    string Stage,
    string? Availability,
    decimal? ListPrice,
    decimal? PreviousPrice,
    decimal? HoaMonthly,
    decimal? MonthlyCost,
    int? Rank,
    decimal? Score,
    int RatedCategories,
    int TotalCategories,
    bool IsFavorite,
    bool IsNewFavorite,
    string? RecentChange,
    DateTimeOffset? RecentChangeAt,
    bool HasPhoto = false,
    IReadOnlyList<StageOptionDto>? QuickActions = null,
    double? Latitude = null,
    double? Longitude = null,
    bool HasOneHomeLink = false,
    decimal? Beds = null,
    decimal? Baths = null,
    int? SquareFeet = null,
    string? Area = null,
    int? DaysOnMarket = null,
    IReadOnlyList<int>? DaysOnMarketParts = null,
    DateTimeOffset? RelistedAt = null,
    string? Group = null,
    string? PossibleDuplicateOf = null);

public sealed record HomeListDto(
    IReadOnlyList<HomeCardDto> Homes,
    int NewFavoritesWaiting,
    bool CostAssumptionsComplete,
    SyncStatusDto Sync,
    string View,
    string Sort = "",
    string Dir = "",
    string Size = "",
    IReadOnlyList<RelistNoticeDto>? Relisted = null,
    IReadOnlyList<DuplicateNoticeDto>? Duplicates = null);

/// <summary>A home that was relisted under a new MLS number lately: shown at the top of the list, like "new favorites are waiting".</summary>
public sealed record RelistNoticeDto(int HomeId, string Name, string Text, DateTimeOffset At);

/// <summary>
/// A home that looks like one the household already has (same address, different MLS number) and that Homey could not merge by itself: shown at the
/// top of the list so a "new favorite" that is really a home you passed on is not mistaken for a new one. HomeId is the home to open and answer on.
/// </summary>
public sealed record DuplicateNoticeDto(int HomeId, string Name, int OtherId, string OtherName, string OtherMls, string OtherStage);

/// <summary>"This may be the same home as another one Homey holds": asked on the home's page when Homey is not sure enough to merge them itself.</summary>
public sealed record RelistQuestionDto(int OtherId, string OtherName, string OtherMls, string? OtherAddress, string? OtherStatus, bool OtherIsKept);

public sealed record RelistAnswerDto(int OtherId);
public sealed record RelistResultDto(int HomeId, string Message);

public sealed record HoaFeeDto(string Name, decimal Amount, string Frequency, string Source, decimal MonthlyEquivalent);

public sealed record PricePointDto(DateTimeOffset At, decimal? Price, string? Availability);

public sealed record ChangeDto(DateTimeOffset At, int HomeId, string HomeName, string Text, string Kind);

public sealed record RatingCategoryDto(int Id, string Name, decimal Weight);

public sealed record RatingDto(int CategoryId, string Category, string? Value);

public sealed record AssessmentDto(int? Rank, string? Notes, IReadOnlyList<RatingDto> Ratings, decimal? Score, uint Version);

/// <summary><c>Order</c> is where the move belongs in a list of buttons (see StageRules): the same on a card, the select-several bar and the home page.</summary>
public sealed record StageOptionDto(string To, string Label, string Kind, bool NeedsReasons, IReadOnlyList<string> ReasonChoices, int Order = 0);

public sealed record MonthlyCostDto(
    decimal PrincipalAndInterest, decimal Tax, decimal Insurance, decimal Hoa, decimal Pmi, decimal Total, string TaxSource, IReadOnlyList<string> Warnings);

public sealed record HomeDetailDto(
    int Id,
    string DisplayName,
    string? Nickname,
    string? Address,
    string MlsNumber,
    decimal? Beds,
    decimal? Baths,
    int? SquareFeet,
    int? YearBuilt,
    string Stage,
    DateTimeOffset? StageChangedAt,
    IReadOnlyList<string> PassReasons,
    string? PassNote,
    bool IsNewFavorite,
    string? Availability,
    decimal? ListPrice,
    decimal? PreviousPrice,
    decimal? TaxAnnual,
    IReadOnlyList<HoaFeeDto> HoaFees,
    decimal HoaMonthlyTotal,
    decimal HoaOneTimeTotal,
    bool HoaNoneConfirmed,
    MonthlyCostDto? MonthlyCost,
    bool CostAssumptionsComplete,
    IReadOnlyList<PricePointDto> PriceHistory,
    IReadOnlyList<ChangeDto> Changes,
    AssessmentDto Assessment,
    IReadOnlyList<RatingCategoryDto> Categories,
    IReadOnlyList<StageOptionDto> StageOptions,
    IReadOnlyList<string> History,
    TourDto? Tour = null,
    bool HasPhoto = false,
    double? Latitude = null,
    double? Longitude = null,
    IReadOnlyList<ListingLinkDto>? Links = null,
    bool HasOneHomeLink = false,
    bool IsOneHomeFavorite = false,
    RelistNoticeDto? Relisted = null,
    RelistQuestionDto? RelistQuestion = null,
    string? SavePageUnavailable = null);

/// <summary>A link to the home on a listing site the buyers pasted when they added it.</summary>
public sealed record ListingLinkDto(string Site, string Url);

/// <summary>Where to send the buyer to see the home in OneHome. Carries the agent's key, so it is only ever used for one redirect.</summary>
public sealed record OneHomeLinkDto(string Url);

/// <summary>Move several homes to the same stage at once (the homes list's "select several"). Reasons and note are shared by all.</summary>
public sealed record BulkStageDto(IReadOnlyList<int> Ids, string To, IReadOnlyList<string>? Reasons, string? Note);

public sealed record BulkStageResultDto(int Changed, int Skipped, string Message);

public sealed record AssessmentUpdateDto(int? Rank, string? Notes, Dictionary<int, string?> Ratings, uint? Version);

public sealed record NicknameUpdateDto(string? Nickname);

public sealed record TourDto(
    int Id, int HomeId, string HomeName, string? Address, string Status, string? PreferredTimes, string? NoteToAgent,
    DateTimeOffset? ScheduledAt, string? AgentNote, string? DeclinedReason, string? Outcome, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, string HomeStage, int? StopOrder = null)
{
    /// <summary>True until the tour is done or cancelled.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOpen => Status is "requested" or "confirmed" or "declined" or "rescheduled";
}

public sealed record TourListDto(IReadOnlyList<TourDto> Upcoming, IReadOnlyList<TourDto> Waiting, IReadOnlyList<TourDto> Recent);

/// <summary>Every dated tour that is confirmed or finished, of any age: what the tour-day sheet is built from.</summary>
public sealed record TourSheetDto(IReadOnlyList<TourDto> Tours);

public sealed record TourRequestDto(string? PreferredTimes, string? NoteToAgent);

public sealed record TourDateDto(DateTimeOffset ScheduledAt, string? AgentNote);

/// <summary>The tour-day sheet's order for one date: the tours listed first come first.</summary>
public sealed record TourOrderDto(IReadOnlyList<int> TourIds);

public sealed record TourCompleteDto(string? Outcome, IReadOnlyList<string>? Reasons, string? Note, Dictionary<int, string?>? Ratings);

/// <summary>The new ranking: the homes the buyer ranks, best first. Active homes left out lose their rank.</summary>
public sealed record RankingDto(IReadOnlyList<int> PropertyIds);

public sealed record AddHomeDto(string? Input);

public sealed record AddHomeResultDto(int HomeId, string Message, bool AlreadyHad);

public sealed record StageChangeDto(string To, IReadOnlyList<string>? Reasons, string? Note);

public sealed record CostAssumptionsDto(
    decimal? InterestRate, int TermYears, decimal? DownPaymentPct, decimal? PropertyTaxRate, decimal? InsuranceAnnual, decimal PmiAnnualRate);

public sealed record ChangeFeedDto(IReadOnlyList<ChangeDto> Changes, SyncStatusDto Sync);

public sealed record SyncRunDto(string Outcome, int HomesChecked, int HomesChanged, int HomesLinked, int EventsWritten, string? Message, int? RetryAfterSeconds, IReadOnlyList<int>? RelistedHomeIds = null, IReadOnlyList<int>? PossibleDuplicateHomeIds = null);

public sealed record MemberDto(int Id, string Name);

public sealed record ApiErrorDto(string Message);
