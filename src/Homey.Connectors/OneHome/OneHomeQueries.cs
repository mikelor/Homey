namespace Homey.Connectors.OneHome;

/// <summary>
/// The only GraphQL documents Homey sends. All are queries (no mutations). Field sets were captured from the
/// live schema during the R0 spike; removed on purpose: UnparsedAddress (no longer in the schema) and
/// createdBy/updatedBy (server-side error), so do not add them back without checking the live schema.
/// </summary>
public static class OneHomeQueries
{
    public const string FavoritesPage = """
query FavoritesPage($groupId: String!, $isFavorite: Boolean, $browseParameter: BrowseParameter) {
  listingSentimentsSorted(groupId: $groupId, isFavorite: $isFavorite, browseParameter: $browseParameter) {
    pageInfo { totalElements totalPages pageNumber pageSize }
    listings {
      id
      property {
        ListingId StandardStatus ListPrice PreviousListPrice MajorChangeType MajorChangeTimestamp
        StreetNumber StreetName City Latitude Longitude
        LivingArea BuildingAreaTotal BedroomsTotal BathroomsFull BathroomsHalf BathroomsTotalInteger
        SubdivisionName ListingContractDate
      }
      media { Order MediaKey Image { Medium { mediaUrl } } }
    }
  }
}
""";

    public const string ListingDetail = """
query ListingDetail($listingId: String!, $groupId: String!, $savedSearchId: String, $suppressEvent: Boolean = true) {
  listingDetail(listingId: $listingId, groupId: $groupId, savedSearchId: $savedSearchId, suppressEvent: $suppressEvent) {
    id
    property {
      ListingId StandardStatus ListPrice PreviousListPrice MajorChangeType MajorChangeTimestamp YearBuilt
      AssociationYN AssociationName AssociationFee AssociationFeeFrequency
      AssociationName2 AssociationFee2 AssociationFee2Frequency
      AssociationFee3 AssociationFee3Frequency
      TaxAnnualAmount TaxYear TaxAssessedValue Latitude Longitude
      LivingArea BuildingAreaTotal BedroomsTotal BathroomsFull BathroomsHalf BathroomsTotalInteger
        SubdivisionName ListingContractDate PropertyType
    }
    customProperty { AssociationFeeTotal AssociationFeeTotalFrequency AdditionalFee AdditionalFeeFrequency AdditionalFeeDescription MembershipFee MembershipFeeFrequency }
    media { Order MediaKey Image { Medium { mediaUrl } } }
  }
}
""";

    /// <summary>Every photo of a listing (with its caption) and the agent's description, for saving a home as a page. Only the fields named here: they are all in the live schema.</summary>
    public const string ListingPhotos = """
query ListingPhotos($listingId: String!, $groupId: String!, $savedSearchId: String, $suppressEvent: Boolean = true) {
  listingDetail(listingId: $listingId, groupId: $groupId, savedSearchId: $savedSearchId, suppressEvent: $suppressEvent) {
    id
    property { PublicRemarks }
    media { Order MediaKey MediaType ShortDescription Image { Medium { mediaUrl } } }
  }
}
""";

    /// <summary>Free-text address search. Returns candidates with their listing ids; no status or price history.</summary>
    public const string ListingSuggestions = """
query ListingSuggestionsSearch($browseParameter: String!, $groupId: String) {
  listingSuggestionsSearch(browseParameter: $browseParameter, groupId: $groupId) {
    id listingId city streetName streetNumber listPrice
  }
}
""";
}
