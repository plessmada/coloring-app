using ColoringApp.Api.History;

namespace ColoringApp.Api.Generations.Endpoints;

internal static class GenerationEndpoints
{
    public const string BasePath = "/api/generations";

    public static void MapGenerationEndpoints(this WebApplication app)
    {
        var endpoints = app.MapGroup(BasePath);
        endpoints.MapPost("", GenerationSubmissionEndpoint.SubmitAsync);
        endpoints.MapGet("/{id:guid}", GenerationStatusEndpoint.StatusAsync);
        endpoints.MapGet("/{id:guid}/image", GenerationImageEndpoint.ImageAsync);
        endpoints.MapPost("/{id:guid}/claim", GenerationClaimEndpoint.ClaimAsync);
        endpoints.MapHistoryEndpoints();
    }

    public static string StatusUrl(Guid id) => $"{BasePath}/{id}";

    public static IResult Unavailable() => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "The generation is unavailable.",
        extensions: new Dictionary<string, object?> { ["code"] = "generation_unavailable" });
}
