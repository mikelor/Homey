// GraphQL documents adapted from chrischall/onehome-mcp src/queries.ts (MIT license),
// which mirrors the portal's own web bundle. Throwaway spike code (R0).
static class Queries
{
    const string PageInfo = "fragment pageInfo on PageInfo { totalElements totalPages pageNumber pageSize }";
    const string ImageDetails = "fragment imageDetails on Image { mediaUrl width height size }";
    const string ListingCard = """
fragment listingCard on ListingDetail {
  id hideWhenUnauth
  property { OriginatingSystemKey OriginatingSystemName StreetAdditionalInfo StreetNumber StreetDirPrefix StreetName StreetSuffix StreetDirSuffix UnitNumber City PostalCity StateOrProvince PostalCode NewConstructionYN ListPrice ListingId LivingArea PropertyType PropertySubType BedroomsTotal BathroomsTotalInteger LivingAreaTotal BuildingAreaTotal Latitude Longitude LotSizeArea LotSizeUnits ClosePrice StandardStatus MajorChangeType MajorChangeTimestamp PreviousListPrice }
  media { Order MediaType Image { Thumbnail { ...imageDetails } } }
  customProperty { ListingKey FIPSCode }
}
""";
    const string SavedSearch = "fragment savedSearchData on SavedSearch { id name createdAt updatedAt setType listingIds isActive resourceID userQuery { fieldName type values } }";

    public static readonly (string Op, string Query) GetSavedSearch = ("GetSavedSearchBySearchId",
        "query GetSavedSearchBySearchId($searchId: String!) { savedSearch(id: $searchId) { ...savedSearchData } }\n" + SavedSearch);

    public static readonly (string Op, string Query) GetSavedListings = ("GetSavedListings",
        "query GetSavedListings($groupId: String!, $listingIds: [String!]!, $sort: SortCriteria, $pageInput: PageInput, $savedSearchId: String!, $includeDislikes: Boolean!, $suppressEvent: Boolean!) { listingsBySavedSearchId(groupId: $groupId, osks: $listingIds, sort: $sort, pageInput: $pageInput, savedSearchId: $savedSearchId, includeDislikes: $includeDislikes, suppressEvent: $suppressEvent) { pageInfo { ...pageInfo } listings { ...listingCard } } }\n"
        + PageInfo + "\n" + ListingCard + "\n" + ImageDetails);

    public static readonly (string Op, string Query) ListingById = ("ListingById", """
query ListingById($listingId: String!, $groupId: String!, $savedSearchId: String, $suppressEvent: Boolean = true) {
  listingDetail(listingId: $listingId, groupId: $groupId, savedSearchId: $savedSearchId, suppressEvent: $suppressEvent) {
    id createdAt hideWhenUnauth
    property { ListingId StandardStatus ListPrice PreviousListPrice MajorChangeType MajorChangeTimestamp ClosePrice YearBuilt AssociationFee AssociationFeeFrequency TaxAnnualAmount TaxYear LivingArea BedroomsTotal BathroomsTotalInteger LotSizeArea LotSizeUnits PropertyType PropertySubType City StateOrProvince PostalCode PublicRemarks }
    customProperty { ListingKey FIPSCode }
    openHouse { OpenHouseDate OpenHouseStartTime OpenHouseEndTime OpenHouseStatus }
  }
}
""");
}
