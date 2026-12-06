using System.Text.Json.Nodes;

using Microsoft.OpenApi;

using Swashbuckle.AspNetCore.SwaggerGen;

using TripMate.Application.Features.PointsOfInterest.AdminDetail;
using TripMate.Application.Features.PointsOfInterest.Common;
using TripMate.Application.Features.PointsOfInterest.Create;
using TripMate.Application.Features.PointsOfInterest.Detail;
using TripMate.Application.Features.PointsOfInterest.Explore;
using TripMate.Application.Features.PointsOfInterest.Update;
using TripMate.Domain.Entities;
using TripMate.Domain.Enums;

namespace TripMate.Api.OpenApi;

public sealed class PoiContractSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema mutableSchema)
        {
            return;
        }

        if (context.Type == typeof(CreatePoiCommand))
        {
            ConfigureCreateRequest(mutableSchema);
            return;
        }

        if (context.Type == typeof(UpdatePoiCommand))
        {
            ConfigureUpdateRequest(mutableSchema);
            return;
        }

        if (context.Type == typeof(UpdatePoiResultDto))
        {
            ConfigureUpdateResult(mutableSchema);
            return;
        }

        if (context.Type == typeof(AdminPoiDetailDto))
        {
            ConfigureAdminDetail(mutableSchema);
            return;
        }

        if (context.Type == typeof(AdminPoiCommercialLinksDto))
        {
            RequireEveryProperty(mutableSchema);
            return;
        }

        if (context.Type == typeof(AdminPoiReferencesDto))
        {
            RequireEveryProperty(mutableSchema);
            RemoveNullType(Property(mutableSchema, nameof(AdminPoiReferencesDto.ReferenceSnapshotToken)));
            return;
        }

        if (context.Type == typeof(CreatePoiOpeningHourInput))
        {
            ConfigureOpeningHoursInput(mutableSchema);
            return;
        }

        if (context.Type == typeof(PoiResponseDto))
        {
            ConfigureResponse(mutableSchema);
            return;
        }

        if (context.Type == typeof(PoiOpeningHourDto))
        {
            RequireEveryProperty(mutableSchema);
            return;
        }

        if (context.Type == typeof(PagedPoiResponseDto))
        {
            RequireEveryProperty(mutableSchema);
            RemoveNullType(Property(mutableSchema, "items"));
            return;
        }

        if (context.Type == typeof(PoiListItemDto))
        {
            ConfigurePoiListItem(mutableSchema);
            return;
        }

        if (context.Type == typeof(PoiDetailDto))
        {
            ConfigurePoiDetail(mutableSchema);
            return;
        }

        if (context.Type == typeof(PoiPhotoDto))
        {
            RequireEveryProperty(mutableSchema);
            RemoveNullType(Property(mutableSchema, "url"));
            return;
        }

        if (context.Type == typeof(PoiTagDto))
        {
            RequireEveryProperty(mutableSchema);
            RemoveNullType(Property(mutableSchema, "name"));
            return;
        }
    }

    private static void ConfigureCreateRequest(OpenApiSchema schema)
    {
        schema.Required = new HashSet<string>
        {
            "name",
            "categoryId",
            "latitude",
            "longitude",
        };

        var name = Property(schema, "name");
        name.MinLength = 1;
        name.MaxLength = PointOfInterest.NameMaxLength;
        RemoveNullType(name);

        Property(schema, "categoryId").Minimum = "1";

        var latitude = Property(schema, "latitude");
        latitude.Minimum = "-90";
        latitude.Maximum = "90";
        RemoveNullType(latitude);

        var longitude = Property(schema, "longitude");
        longitude.Minimum = "-180";
        longitude.Maximum = "180";
        RemoveNullType(longitude);

        Property(schema, "address").MaxLength = PointOfInterest.AddressMaxLength;
        Property(schema, "description").MaxLength = PointOfInterest.DescriptionMaxLength;

        var averageDuration = Property(schema, "averageVisitDurationMinutes");
        averageDuration.Minimum = "1";
        averageDuration.Default = JsonValue.Create(
            PointOfInterest.DefaultAverageVisitDurationMinutes);

        Properties(schema)["indoorOutdoor"] = new OpenApiSchema
        {
            Type = JsonSchemaType.String | JsonSchemaType.Null,
            Enum = Enum.GetNames<IndoorOutdoorType>()
                .Select(name => JsonValue.Create(name)!)
                .Cast<JsonNode>()
                .Append(null!)
                .ToList(),
            Default = JsonValue.Create(nameof(IndoorOutdoorType.Outdoor)),
        };

        Property(schema, "hasShelter").Default = JsonValue.Create(false);
        Property(schema, "confirmDuplicate").Default = JsonValue.Create(false);
        Property(schema, "openingHours").MaxItems = 7;

        var tagIds = Property(schema, "tagIds");
        tagIds.UniqueItems = true;
        if (tagIds.Items is OpenApiSchema tagId)
        {
            tagId.Minimum = "1";
        }
    }

    private static void ConfigureUpdateRequest(OpenApiSchema schema)
    {
        // UpdatePoiCommand is a full replace: every field except the optional text fields and the
        // confirmation helpers must be sent. PoiId is route-only and Status cannot be changed here.
        schema.Required = JsonNames(
            schema,
            nameof(UpdatePoiCommand.Name),
            nameof(UpdatePoiCommand.CategoryId),
            nameof(UpdatePoiCommand.Latitude),
            nameof(UpdatePoiCommand.Longitude),
            nameof(UpdatePoiCommand.IndoorOutdoor),
            nameof(UpdatePoiCommand.AverageVisitDurationMinutes),
            nameof(UpdatePoiCommand.HasShelter),
            nameof(UpdatePoiCommand.OpeningHours),
            nameof(UpdatePoiCommand.TagIds),
            nameof(UpdatePoiCommand.ExpectedUpdatedAtUtc));

        var name = Property(schema, nameof(UpdatePoiCommand.Name));
        name.MinLength = 1;
        name.MaxLength = PointOfInterest.NameMaxLength;
        RemoveNullType(name);

        Property(schema, nameof(UpdatePoiCommand.CategoryId)).Minimum = "1";

        var latitude = Property(schema, nameof(UpdatePoiCommand.Latitude));
        latitude.Minimum = "-90";
        latitude.Maximum = "90";
        RemoveNullType(latitude);

        var longitude = Property(schema, nameof(UpdatePoiCommand.Longitude));
        longitude.Minimum = "-180";
        longitude.Maximum = "180";
        RemoveNullType(longitude);

        Property(schema, nameof(UpdatePoiCommand.Address)).MaxLength = PointOfInterest.AddressMaxLength;
        Property(schema, nameof(UpdatePoiCommand.Description)).MaxLength = PointOfInterest.DescriptionMaxLength;

        var averageDuration = Property(schema, nameof(UpdatePoiCommand.AverageVisitDurationMinutes));
        averageDuration.Minimum = "1";
        RemoveNullType(averageDuration);

        Properties(schema)[JsonName(schema, nameof(UpdatePoiCommand.IndoorOutdoor))] = new OpenApiSchema
        {
            Type = JsonSchemaType.String,
            Enum = Enum.GetNames<IndoorOutdoorType>()
                .Select(name => JsonValue.Create(name)!)
                .Cast<JsonNode>()
                .ToList(),
        };

        RemoveNullType(Property(schema, nameof(UpdatePoiCommand.HasShelter)));
        Property(schema, nameof(UpdatePoiCommand.ConfirmDuplicate)).Default = JsonValue.Create(false);

        var openingHours = Property(schema, nameof(UpdatePoiCommand.OpeningHours));
        openingHours.MaxItems = 7;
        RemoveNullType(openingHours);

        var tagIds = Property(schema, nameof(UpdatePoiCommand.TagIds));
        tagIds.UniqueItems = true;
        RemoveNullType(tagIds);
        if (tagIds.Items is OpenApiSchema tagId)
        {
            tagId.Minimum = "1";
        }

        RemoveNullType(Property(schema, nameof(UpdatePoiCommand.ExpectedUpdatedAtUtc)));
    }

    private static void ConfigureUpdateResult(OpenApiSchema schema)
    {
        RequireEveryProperty(schema);
        RemoveNullType(Property(schema, nameof(UpdatePoiResultDto.MessageCode)));
        RemoveNullType(Property(schema, nameof(UpdatePoiResultDto.Message)));
        RemoveNullType(Property(schema, nameof(UpdatePoiResultDto.ChangedFields)));
    }

    private static void ConfigureAdminDetail(OpenApiSchema schema)
    {
        RequireEveryProperty(schema);
        RemoveNullType(Property(schema, nameof(AdminPoiDetailDto.Name)));
        RemoveNullType(Property(schema, nameof(AdminPoiDetailDto.CategoryName)));
        RemoveNullType(Property(schema, nameof(AdminPoiDetailDto.OpeningHours)));
        RemoveNullType(Property(schema, nameof(AdminPoiDetailDto.TagIds)));
        RemoveNullType(Property(schema, nameof(AdminPoiDetailDto.Photos)));
    }

    private static void ConfigureOpeningHoursInput(OpenApiSchema schema)
    {
        schema.Required = new HashSet<string> { "dayOfWeek" };
        var dayOfWeek = Property(schema, "dayOfWeek");
        dayOfWeek.Minimum = "0";
        dayOfWeek.Maximum = "6";
        RemoveNullType(dayOfWeek);
    }

    private static void ConfigureResponse(OpenApiSchema schema)
    {
        RequireEveryProperty(schema);
        RemoveNullType(Property(schema, "name"));
        RemoveNullType(Property(schema, "createdById"));
        RemoveNullType(Property(schema, "openingHours"));
        RemoveNullType(Property(schema, "tagIds"));
    }

    private static void ConfigurePoiListItem(OpenApiSchema schema)
    {
        RequireEveryProperty(schema);
        RemoveNullType(Property(schema, "name"));
        RemoveNullType(Property(schema, "categoryName"));
    }

    private static void ConfigurePoiDetail(OpenApiSchema schema)
    {
        RequireEveryProperty(schema);
        RemoveNullType(Property(schema, "name"));
        RemoveNullType(Property(schema, "categoryName"));
        RemoveNullType(Property(schema, "openingHours"));
        RemoveNullType(Property(schema, "photos"));
        RemoveNullType(Property(schema, "tags"));
    }

    private static void RequireEveryProperty(OpenApiSchema schema) =>
        schema.Required = Properties(schema).Keys.ToHashSet(StringComparer.Ordinal);

    private static OpenApiSchema Property(OpenApiSchema schema, string name) =>
        Properties(schema).TryGetValue(JsonName(schema, name), out var property)
        && property is OpenApiSchema mutableProperty
            ? mutableProperty
            : throw new InvalidOperationException($"POI OpenAPI property '{name}' was not generated.");

    // Matches a generated (camelCase) property key case-insensitively so callers can pass nameof(...).
    private static string JsonName(OpenApiSchema schema, string name) =>
        Properties(schema).Keys.FirstOrDefault(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"POI OpenAPI property '{name}' was not generated.");

    private static HashSet<string> JsonNames(OpenApiSchema schema, params string[] names) =>
        names.Select(name => JsonName(schema, name)).ToHashSet(StringComparer.Ordinal);

    private static IDictionary<string, IOpenApiSchema> Properties(OpenApiSchema schema) =>
        schema.Properties
        ?? throw new InvalidOperationException("POI OpenAPI properties were not generated.");

    private static void RemoveNullType(OpenApiSchema schema)
    {
        if (schema.Type.HasValue)
        {
            schema.Type &= ~JsonSchemaType.Null;
        }
    }
}
