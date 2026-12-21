using System.Globalization;
using System.Linq.Expressions;
using System.Text;

using MediatR;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using TripMate.Application.Common.Interfaces;
using TripMate.Application.Common.Models;
using TripMate.Application.Features.Tours.SemanticSearch;
using TripMate.Application.Features.Tours.Shared;
using TripMate.Application.Features.TripReviews.Common;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Application.Features.Tours.Search;

public sealed class SearchToursQueryHandler(
    IApplicationDbContext dbContext,
    IDateTimeProvider dateTimeProvider,
    ILogger<SearchToursQueryHandler> logger,
    ITourSemanticSearchProvider? semanticSearch = null)
    : IRequestHandler<SearchToursQuery, Result<PagedToursResponseDto>>
{
    public const string AvailabilitySnapshotQueryTag = "TM70_UC24_AVAILABILITY_SNAPSHOT";
    private const string Currency = "VND";
    private const string SearchCollation = "Latin1_General_100_CI_AI";
    private const int DefaultHybridLexicalCap = 500;

    public async Task<Result<PagedToursResponseDto>> Handle(
        SearchToursQuery request,
        CancellationToken cancellationToken)
    {
        var destination = TourSearchCriteria.NormalizeDestination(request.Destination);
        var keyword = Normalize(request.Keyword);
        var tokens = keyword?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        var resolvedSort = request.Sort
            ?? (keyword is null ? SearchToursQuery.SortDepartureDate : SearchToursQuery.SortRelevance);
        var now = dateTimeProvider.UtcNow.ToUniversalTime();
        var hasDates = request.DepartureDate.HasValue
            || request.StartDate.HasValue
            || request.EndDate.HasValue;
        var lowerInclusive = DateTimeOffset.MinValue;
        var upperExclusive = DateTimeOffset.MaxValue;

        if (request.DepartureDate.HasValue)
        {
            EnsureDateBounds(request.DepartureDate.Value, out lowerInclusive, out upperExclusive);
        }
        else
        {
            if (request.StartDate.HasValue)
            {
                EnsureDateBounds(request.StartDate.Value, out lowerInclusive, out _);
            }

            if (request.EndDate.HasValue)
            {
                EnsureDateBounds(request.EndDate.Value, out _, out upperExclusive);
            }
        }

        // Execute semantic retrieval before opening the SERIALIZABLE SQL transaction so no DB
        // range locks are held during external HTTP I/O, and so dependency failures fall back
        // gracefully to authoritative SQL lexical search.
        TourSemanticRetrievalResult? semanticResult = null;
        if (keyword is not null && semanticSearch is { IsEnabled: true })
        {
            semanticResult = await semanticSearch.RetrieveCandidatesAsync(keyword, cancellationToken);
        }

        bool useHybrid = semanticResult is { IsAvailable: true } && tokens.Length > 0;
        bool useSqlCollation = dbContext.SupportsSqlServerCollation;

        var snapshot = await dbContext.ExecuteInSerializableTransactionAsync(
            async transactionCancellationToken =>
            {
                var tours = dbContext.Tours
                    .AsNoTracking()
                    .Where(tour =>
                        (tour.Status == TourStatus.Published
                         || (tour.Status == TourStatus.Approved
                             && tour.PublishedAtUtc.HasValue
                             && tour.PublishedAtUtc.Value <= now))
                        && tour.OperatorProfile.ApprovalStatus == OperatorApprovalStatus.Approved
                        && tour.OperatorProfile.User.Status == AccountStatus.Active);

                if (destination is not null)
                {
                    tours = useSqlCollation
                        ? tours.Where(tour => tour.Destinations.Any(link =>
                            EF.Functions.Collate(link.Destination.Name, SearchCollation)
                                .Contains(destination)))
                        : tours.Where(tour => tour.Destinations.Any(link =>
                            ContainsAccentInsensitive(link.Destination.Name, destination)));
                }

                if (request.MinPrice.HasValue)
                {
                    tours = tours.Where(tour => tour.BasePrice >= request.MinPrice.Value);
                }

                if (request.MaxPrice.HasValue)
                {
                    tours = tours.Where(tour => tour.BasePrice <= request.MaxPrice.Value);
                }

                if (request.DurationDays.HasValue)
                {
                    tours = tours.Where(tour => tour.DurationDays == request.DurationDays.Value);
                }

                if (request.Category is not null)
                {
                    tours = tours.Where(tour => tour.Category != null
                        && tour.Category.IsActive
                        && tour.Category.Code == request.Category);
                }

                if (hasDates)
                {
                    // TM-70 finding P1-TM70-1: a date filter alone (bookableOnly=false, the Web/
                    // Mobile default) must still exclude departures already in the past — the
                    // lowerInclusive/upperExclusive window the caller supplied can itself be in the
                    // past, and without this guard a tour whose only matching schedule has already
                    // departed is returned as if it were still available.
                    tours = tours.Where(tour => tour.Schedules.Any(schedule =>
                        schedule.Status != TourScheduleStatus.Cancelled
                        && schedule.EndAtUtc > schedule.StartAtUtc
                        && schedule.StartAtUtc >= lowerInclusive
                        && schedule.StartAtUtc < upperExclusive
                        && schedule.StartAtUtc >= now));
                }

                long[] rawSemanticIds = useHybrid
                    ? semanticResult!.Matches.Select(match => match.TourId).Distinct().ToArray()
                    : [];

                if (useHybrid)
                {
                    tours = tours.Where(BuildKeywordOrSemanticExpression(tokens, rawSemanticIds, useSqlCollation));
                }
                else
                {
                    tours = ApplyLexicalTokens(tours, tokens, useSqlCollation);
                }

                var publishedRatings = PublicTourRatingProjection.Query(dbContext, tours);

                if (request.MinimumRating.HasValue)
                {
                    var minimum = request.MinimumRating.Value;
                    var ratedIds = publishedRatings
                        .Where(rating => rating.RawAverage >= minimum)
                        .Select(rating => rating.TourId);
                    tours = tours.Where(tour => ratedIds.Contains(tour.Id));
                }

                long[] bookableScheduleIds = request.BookableOnly
                    ? await PublicTourBookability.ReadScheduleIdsAsync(tours, now, transactionCancellationToken)
                    : [];
                if (request.BookableOnly)
                {
                    tours = tours.Where(tour => tour.Schedules.Any(schedule => bookableScheduleIds.Contains(schedule.Id)
                        && (!hasDates || (schedule.StartAtUtc >= lowerInclusive && schedule.StartAtUtc < upperExclusive))));
                }

                long totalCount;
                SearchCandidate[] pageRows;
                long offset = ((long)request.Page - 1) * request.PageSize;

                if (useHybrid)
                {
                    var lexicalTours = ApplyLexicalTokens(tours, tokens, useSqlCollation);
                    bool hasLexicalMatches = await lexicalTours.AnyAsync(transactionCancellationToken);

                    HashSet<long> eligibleSemanticIdSet = rawSemanticIds.Length == 0
                        ? []
                        : (await tours.Where(tour => rawSemanticIds.Contains(tour.Id))
                            .Select(tour => tour.Id)
                            .ToArrayAsync(transactionCancellationToken)).ToHashSet();

                    TourSemanticMatch[] eligibleSemanticMatches = semanticResult!.Matches
                        .Where(match => eligibleSemanticIdSet.Contains(match.TourId))
                        .ToArray();

                    IReadOnlyList<TourSemanticMatch> gatedSemantic = TourHybridRanking.GateSemanticMatches(
                        eligibleSemanticMatches,
                        hasLexicalMatches,
                        semanticSearch!.Scoring);
                    long[] gatedSemanticIds = gatedSemantic.Select(match => match.TourId).ToArray();

                    if (!hasLexicalMatches && gatedSemanticIds.Length == 0)
                    {
                        return new SearchPageSnapshot(
                            0,
                            [],
                            new Dictionary<long, IReadOnlyList<string>>(),
                            new Dictionary<long, string>());
                    }

                    IQueryable<Tour> unionTours = gatedSemanticIds.Length == 0
                        ? lexicalTours
                        : !hasLexicalMatches
                            ? tours.Where(tour => gatedSemanticIds.Contains(tour.Id))
                            : tours.Where(BuildKeywordOrSemanticExpression(tokens, gatedSemanticIds, useSqlCollation));

                    totalCount = await unionTours.LongCountAsync(transactionCancellationToken);
                    if (offset >= totalCount || offset > int.MaxValue)
                    {
                        pageRows = [];
                    }
                    else if (resolvedSort != SearchToursQuery.SortRelevance || gatedSemantic.Count == 0)
                    {
                        var unionCandidates = ProjectCandidates(
                            unionTours,
                            publishedRatings,
                            bookableScheduleIds,
                            request.BookableOnly,
                            hasDates,
                            lowerInclusive,
                            upperExclusive,
                            now);
                        pageRows = await Order(unionCandidates, resolvedSort, tokens, useSqlCollation)
                            .Skip((int)offset)
                            .Take(request.PageSize)
                            .ToArrayAsync(transactionCancellationToken);
                    }
                    else
                    {
                        int lexicalCap = (int)Math.Min(int.MaxValue, Math.Max(DefaultHybridLexicalCap, offset + request.PageSize));
                        long[] lexicalRankedIds = hasLexicalMatches
                            ? await Order(
                                    ProjectCandidates(
                                        lexicalTours,
                                        publishedRatings,
                                        bookableScheduleIds,
                                        request.BookableOnly,
                                        hasDates,
                                        lowerInclusive,
                                        upperExclusive,
                                        now),
                                    SearchToursQuery.SortRelevance,
                                    tokens,
                                    useSqlCollation)
                                .Take(lexicalCap)
                                .Select(candidate => candidate.Id)
                                .ToArrayAsync(transactionCancellationToken)
                            : [];

                        long[] fusedCandidateIds = lexicalRankedIds.Concat(gatedSemanticIds).Distinct().ToArray();
                        Dictionary<long, TourHybridCandidateMeta> candidateMeta = await (
                                from tour in unionTours
                                where fusedCandidateIds.Contains(tour.Id)
                                join rating in publishedRatings on tour.Id equals rating.TourId
                                select new TourHybridCandidateMeta(tour.Id, tour.Title, rating.RawAverage))
                            .ToDictionaryAsync(meta => meta.TourId, transactionCancellationToken);

                        TourHybridFusionResult fused = TourHybridRanking.Fuse(
                            lexicalRankedIds,
                            gatedSemantic,
                            candidateMeta,
                            semanticSearch.Scoring);

                        long[] pageIdsInOrder = offset >= fused.RankedTourIds.Count
                            ? []
                            : fused.RankedTourIds
                                .Skip((int)offset)
                                .Take(request.PageSize)
                                .ToArray();

                        if (pageIdsInOrder.Length == 0)
                        {
                            pageRows = [];
                        }
                        else
                        {
                            Dictionary<long, SearchCandidate> rowsById = await ProjectCandidates(
                                    unionTours.Where(tour => pageIdsInOrder.Contains(tour.Id)),
                                    publishedRatings,
                                    bookableScheduleIds,
                                    request.BookableOnly,
                                    hasDates,
                                    lowerInclusive,
                                    upperExclusive,
                                    now)
                                .ToDictionaryAsync(candidate => candidate.Id, transactionCancellationToken);
                            pageRows = pageIdsInOrder
                                .Where(rowsById.ContainsKey)
                                .Select(id => rowsById[id])
                                .ToArray();
                        }
                    }
                }
                else
                {
                    totalCount = await tours.LongCountAsync(transactionCancellationToken);
                    var candidates = ProjectCandidates(
                        tours,
                        publishedRatings,
                        bookableScheduleIds,
                        request.BookableOnly,
                        hasDates,
                        lowerInclusive,
                        upperExclusive,
                        now);

                    var ordered = Order(candidates, resolvedSort, tokens, useSqlCollation);
                    pageRows = offset >= totalCount || offset > int.MaxValue
                        ? []
                        : await ordered.Skip((int)offset).Take(request.PageSize)
                            .ToArrayAsync(transactionCancellationToken);
                }

                var pageIds = pageRows.Select(row => row.Id).ToArray();
                var allDestinations = pageIds.Length == 0
                    ? []
                    : await dbContext.TourDestinations
                        .AsNoTracking()
                        .Where(link => pageIds.Contains(link.TourId))
                        .OrderBy(link => link.TourId)
                        .ThenBy(link => link.SequenceNo)
                        .Select(link => new DestinationRow
                        {
                            TourId = link.TourId,
                            Name = link.Destination.Name,
                        })
                        .ToListAsync(transactionCancellationToken);
                var destinationsByTour = allDestinations
                    .GroupBy(link => link.TourId)
                    .ToDictionary(
                        group => group.Key,
                        group => (IReadOnlyList<string>)group.Select(link => link.Name).ToArray());
                var thumbnailsByTour = pageIds.Length == 0
                    ? new Dictionary<long, string>()
                    : await dbContext.TourMedia
                        .AsNoTracking()
                        .Where(media => pageIds.Contains(media.TourId) && media.IsPrimary)
                        .Select(media => new { media.TourId, media.DeliveryUrl })
                        .ToDictionaryAsync(
                            media => media.TourId,
                            media => media.DeliveryUrl,
                            transactionCancellationToken);

                return new SearchPageSnapshot(
                    totalCount,
                    pageRows,
                    destinationsByTour,
                    thumbnailsByTour);
            },
            cancellationToken);

        var items = snapshot.PageRows.Select(row => MapItem(
                row,
                snapshot.DestinationsByTour.GetValueOrDefault(row.Id) ?? [],
                snapshot.ThumbnailsByTour.GetValueOrDefault(row.Id)))
            .ToArray();
        var totalPages = snapshot.TotalCount / request.PageSize
            + (snapshot.TotalCount % request.PageSize == 0 ? 0 : 1);

        return Result.Success(new PagedToursResponseDto(
            request.Page,
            request.PageSize,
            snapshot.TotalCount,
            totalPages,
            now.UtcDateTime,
            items));
    }

    private static IQueryable<Tour> ApplyLexicalTokens(
        IQueryable<Tour> tours,
        string[] tokens,
        bool useSqlCollation)
    {
        foreach (var token in tokens)
        {
            var searchToken = token;
            tours = useSqlCollation
                ? tours.Where(tour =>
                    EF.Functions.Collate(tour.Title, SearchCollation).Contains(searchToken)
                    || EF.Functions.Collate(
                        tour.OperatorProfile.CompanyName,
                        SearchCollation).Contains(searchToken)
                    || tour.Destinations.Any(link =>
                        EF.Functions.Collate(link.Destination.Name, SearchCollation)
                            .Contains(searchToken)))
                : tours.Where(tour =>
                    ContainsAccentInsensitive(tour.Title, searchToken)
                    || ContainsAccentInsensitive(tour.OperatorProfile.CompanyName, searchToken)
                    || tour.Destinations.Any(link =>
                        ContainsAccentInsensitive(link.Destination.Name, searchToken)));
        }

        return tours;
    }

    private static Expression<Func<Tour, bool>> BuildKeywordOrSemanticExpression(
        string[] tokens,
        long[] semanticIds,
        bool useSqlCollation)
    {
        var parameter = Expression.Parameter(typeof(Tour), "tour");
        Expression lexicalBody = Expression.Constant(true);
        foreach (var token in tokens)
        {
            var searchToken = token;
            Expression<Func<Tour, bool>> tokenPredicate = useSqlCollation
                ? tour =>
                    EF.Functions.Collate(tour.Title, SearchCollation).Contains(searchToken)
                    || EF.Functions.Collate(tour.OperatorProfile.CompanyName, SearchCollation).Contains(searchToken)
                    || tour.Destinations.Any(link =>
                        EF.Functions.Collate(link.Destination.Name, SearchCollation).Contains(searchToken))
                : tour =>
                    ContainsAccentInsensitive(tour.Title, searchToken)
                    || ContainsAccentInsensitive(tour.OperatorProfile.CompanyName, searchToken)
                    || tour.Destinations.Any(link =>
                        ContainsAccentInsensitive(link.Destination.Name, searchToken));

            lexicalBody = Expression.AndAlso(
                lexicalBody,
                new ParameterReplacementVisitor(tokenPredicate.Parameters[0], parameter)
                    .Visit(tokenPredicate.Body)!);
        }

        if (semanticIds.Length == 0)
        {
            return Expression.Lambda<Func<Tour, bool>>(lexicalBody, parameter);
        }

        Expression<Func<Tour, bool>> semanticPredicate = tour => semanticIds.Contains(tour.Id);
        Expression combined = Expression.OrElse(
            lexicalBody,
            new ParameterReplacementVisitor(semanticPredicate.Parameters[0], parameter)
                .Visit(semanticPredicate.Body)!);
        return Expression.Lambda<Func<Tour, bool>>(combined, parameter);
    }

    private static IQueryable<SearchCandidate> ProjectCandidates(
        IQueryable<Tour> tours,
        IQueryable<TourRatingAggregateProjection> publishedRatings,
        long[] bookableScheduleIds,
        bool bookableOnly,
        bool hasDates,
        DateTimeOffset lowerInclusive,
        DateTimeOffset upperExclusive,
        DateTimeOffset now) =>
        (from tour in tours
         join rating in publishedRatings
             on tour.Id equals rating.TourId
         from schedule in tour.Schedules
             .Where(schedule => (!bookableOnly || bookableScheduleIds.Contains(schedule.Id))
                 && schedule.Status != TourScheduleStatus.Cancelled
                 && schedule.EndAtUtc > schedule.StartAtUtc
                 && schedule.StartAtUtc >= now
                 && (!hasDates
                     || (schedule.StartAtUtc >= lowerInclusive
                         && schedule.StartAtUtc < upperExclusive)))
             .OrderBy(schedule => schedule.StartAtUtc)
             .ThenBy(schedule => schedule.Id)
             .Take(1)
             .DefaultIfEmpty()
         select new SearchCandidate
         {
             Tour = tour,
             Id = tour.Id,
             Title = tour.Title,
             OperatorName = tour.OperatorProfile.CompanyName,
             DurationDays = tour.DurationDays,
             BasePrice = tour.BasePrice,
             RawAverage = rating.RawAverage,
             ScheduleId = schedule == null ? null : (long?)schedule.Id,
             HasRepresentativeSchedule = schedule != null,
             AvailabilityResolved = schedule != null
                 && schedule.Status == TourScheduleStatus.Scheduled
                 && schedule.TotalCapacity > 0
                 && schedule.ReservedCapacity >= 0
                 && schedule.ReservedCapacity <= schedule.TotalCapacity,
             TotalCapacity = schedule == null ? null : (int?)schedule.TotalCapacity,
             ReservedCapacity = schedule == null ? null : (int?)schedule.ReservedCapacity,
             DepartureAtUtc = schedule != null
                 && schedule.Status == TourScheduleStatus.Scheduled
                 && schedule.TotalCapacity > 0
                 && schedule.ReservedCapacity >= 0
                 && schedule.ReservedCapacity <= schedule.TotalCapacity
                 ? (DateTimeOffset?)schedule.StartAtUtc
                 : null,
         }).TagWith(AvailabilitySnapshotQueryTag);

    private static IOrderedQueryable<SearchCandidate> Order(
        IQueryable<SearchCandidate> candidates,
        string sort,
        IReadOnlyList<string> tokens,
        bool useSqlCollation)
    {
        IOrderedQueryable<SearchCandidate> ordered = sort switch
        {
            SearchToursQuery.SortRelevance => OrderByRelevance(candidates, tokens, useSqlCollation)
                .ThenBy(candidate => candidate.RawAverage == null)
                .ThenByDescending(candidate => candidate.RawAverage),
            SearchToursQuery.SortPriceAscending => candidates
                .OrderBy(candidate => candidate.BasePrice),
            SearchToursQuery.SortPriceDescending => candidates
                .OrderByDescending(candidate => candidate.BasePrice),
            SearchToursQuery.SortRating => candidates
                .OrderBy(candidate => candidate.RawAverage == null)
                .ThenByDescending(candidate => candidate.RawAverage),
            _ => candidates
                .OrderBy(candidate => candidate.DepartureAtUtc == null)
                .ThenBy(candidate => candidate.DepartureAtUtc),
        };

        return useSqlCollation
            ? ordered
                .ThenBy(candidate => EF.Functions.Collate(candidate.Title, SearchCollation))
                .ThenBy(candidate => candidate.Id)
            : ordered
                .ThenBy(candidate => NormalizeSortKey(candidate.Title))
                .ThenBy(candidate => candidate.Id);
    }

    private static IOrderedQueryable<SearchCandidate> OrderByRelevance(
        IQueryable<SearchCandidate> candidates,
        IReadOnlyList<string> tokens,
        bool useSqlCollation)
    {
        if (tokens.Count == 0)
        {
            return candidates.OrderBy(_ => 0);
        }

        // Sorting by descending cumulative thresholds is equivalent to sorting by the
        // weakest (maximum) per-token relevance class, while remaining SQL-translatable.
        var exact = AllTokens(tokens, 0, useSqlCollation);
        var prefix = AllTokens(tokens, 1, useSqlCollation);
        var title = AllTokens(tokens, 2, useSqlCollation);
        var destination = AllTokens(tokens, 3, useSqlCollation);
        return candidates.OrderByDescending(exact)
            .ThenByDescending(prefix)
            .ThenByDescending(title)
            .ThenByDescending(destination);
    }

    private static Expression<Func<SearchCandidate, bool>> AllTokens(
        IReadOnlyList<string> tokens,
        int maximumClass,
        bool useSqlCollation)
    {
        var parameter = Expression.Parameter(typeof(SearchCandidate), "candidate");
        Expression body = Expression.Constant(true);
        foreach (var token in tokens)
        {
            var searchToken = token;
            Expression<Func<SearchCandidate, bool>> tokenCondition = (maximumClass, useSqlCollation) switch
            {
                (0, true) => candidate => EF.Functions.Collate(candidate.Tour.Title, SearchCollation) == searchToken,
                (1, true) => candidate => EF.Functions.Collate(candidate.Tour.Title, SearchCollation).StartsWith(searchToken),
                (2, true) => candidate => EF.Functions.Collate(candidate.Tour.Title, SearchCollation).Contains(searchToken),
                (_, true) => candidate => EF.Functions.Collate(candidate.Tour.Title, SearchCollation).Contains(searchToken)
                    || candidate.Tour.Destinations.Any(link =>
                        EF.Functions.Collate(link.Destination.Name, SearchCollation).Contains(searchToken)),
                (0, false) => candidate => EqualsAccentInsensitive(candidate.Tour.Title, searchToken),
                (1, false) => candidate => StartsWithAccentInsensitive(candidate.Tour.Title, searchToken),
                (2, false) => candidate => ContainsAccentInsensitive(candidate.Tour.Title, searchToken),
                (_, false) => candidate => ContainsAccentInsensitive(candidate.Tour.Title, searchToken)
                    || candidate.Tour.Destinations.Any(link =>
                        ContainsAccentInsensitive(link.Destination.Name, searchToken)),
            };
            body = Expression.AndAlso(
                body,
                new ParameterReplacementVisitor(tokenCondition.Parameters[0], parameter)
                    .Visit(tokenCondition.Body)!);
        }

        return Expression.Lambda<Func<SearchCandidate, bool>>(body, parameter);
    }

    private static bool ContainsAccentInsensitive(string? source, string token) =>
        source is not null
        && CultureInfo.InvariantCulture.CompareInfo.IndexOf(
            source,
            token,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private static bool StartsWithAccentInsensitive(string? source, string token) =>
        source is not null
        && CultureInfo.InvariantCulture.CompareInfo.IsPrefix(
            source,
            token,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    private static bool EqualsAccentInsensitive(string? source, string token) =>
        source is not null
        && CultureInfo.InvariantCulture.CompareInfo.Compare(
            source,
            token,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;

    private static string NormalizeSortKey(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c == 'đ' ? 'd' : c == 'Đ' ? 'd' : c));
            }
        }

        return builder.ToString();
    }

    private sealed class ParameterReplacementVisitor(
        ParameterExpression source,
        ParameterExpression target) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == source ? target : base.VisitParameter(node);
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value)
        ? null
        : value.Trim().Normalize(NormalizationForm.FormC);

    private static void EnsureDateBounds(
        DateOnly date,
        out DateTimeOffset lowerInclusive,
        out DateTimeOffset upperExclusive)
    {
        if (!TourSearchCriteria.TryGetDepartureBoundsUtc(
                date,
                out lowerInclusive,
                out upperExclusive))
        {
            throw new InvalidOperationException(
                "SearchToursQuery date bounds must be validated before the handler executes.");
        }
    }

    private TourSearchItemDto MapItem(
        SearchCandidate row,
        IReadOnlyList<string> destinations,
        string? thumbnailUrl)
    {
        var availability = row.HasRepresentativeSchedule switch
        {
            false => "noUpcomingSchedule",
            _ when !row.AvailabilityResolved => "unknown",
            _ when row.ReservedCapacity < row.TotalCapacity => "available",
            _ => "soldOut",
        };
        int? remainingSlots = row.AvailabilityResolved
            ? row.TotalCapacity - row.ReservedCapacity
            : null;
        var exposesBookableSchedule = row.ScheduleId.HasValue && row.AvailabilityResolved;

        if (row.HasRepresentativeSchedule && !row.AvailabilityResolved)
        {
            logger.LogWarning(
                "TM-70 availability unavailable for tour {TourId}; returning a non-bookable result.",
                row.Id);
        }

        return new TourSearchItemDto(
            row.Id.ToString(CultureInfo.InvariantCulture),
            row.Title,
            destinations,
            row.OperatorName,
            row.DurationDays,
            checked((long)row.BasePrice),
            Currency,
            exposesBookableSchedule
                ? row.ScheduleId!.Value.ToString(CultureInfo.InvariantCulture)
                : null,
            exposesBookableSchedule ? row.DepartureAtUtc?.UtcDateTime : null,
            availability,
            remainingSlots,
            thumbnailUrl,
            TripReviewAggregateDto.Round(row.RawAverage));
    }

    private sealed class DestinationRow
    {
        public long TourId { get; init; }
        public string Name { get; init; } = string.Empty;
    }

    private sealed class SearchCandidate
    {
        public Tour Tour { get; init; } = null!;
        public long Id { get; init; }
        public string Title { get; init; } = string.Empty;
        public string OperatorName { get; init; } = string.Empty;
        public int DurationDays { get; init; }
        public decimal BasePrice { get; init; }
        public decimal? RawAverage { get; init; }
        public long? ScheduleId { get; init; }
        public bool HasRepresentativeSchedule { get; init; }
        public bool AvailabilityResolved { get; init; }
        public int? TotalCapacity { get; init; }
        public int? ReservedCapacity { get; init; }
        public DateTimeOffset? DepartureAtUtc { get; init; }
    }

    private sealed record SearchPageSnapshot(
        long TotalCount,
        IReadOnlyList<SearchCandidate> PageRows,
        IReadOnlyDictionary<long, IReadOnlyList<string>> DestinationsByTour,
        IReadOnlyDictionary<long, string> ThumbnailsByTour);
}