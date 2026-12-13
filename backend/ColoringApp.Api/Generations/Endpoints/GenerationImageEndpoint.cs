using ColoringApp.Api.Integrations;

namespace ColoringApp.Api.Generations.Endpoints;

internal static class GenerationImageEndpoint
{
    public static async Task<IResult> ImageAsync(Guid id, HttpContext context, GenerationAccess access,
        PrivateGenerationFiles files)
    {
        var generation = await access.FindOwnedAsync(id, context);
        if (generation is not { Status: GenerationStatus.Succeeded, ImageKey: { } key } || files.OpenImage(key) is not { } image)
        {
            return GenerationEndpoints.Unavailable();
        }

        var download = string.Equals(context.Request.Query["download"], "true", StringComparison.OrdinalIgnoreCase);
        return Results.File(image, "image/png", download ? $"kolorowanka-{id:N}.png" : null);
    }
}
