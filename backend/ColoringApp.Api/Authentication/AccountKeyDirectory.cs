namespace ColoringApp.Api.Authentication;

internal static class AccountKeyDirectory
{
    public static DirectoryInfo Get(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var directory = new DirectoryInfo(configuration["Authentication:KeyDirectory"] ??
            Path.Combine(localData, "ColoringApp.Auth", "keys"));
        var contentRoot = new DirectoryInfo(environment.ContentRootPath);
        var checkout = contentRoot;
        while (checkout.Parent is { } parent && !Directory.Exists(Path.Combine(checkout.FullName, ".git")) &&
            !File.Exists(Path.Combine(checkout.FullName, ".git")))
        {
            checkout = parent;
        }

        var storage = configuration["GenerationStorage:Root"] ?? Path.Combine(localData, "ColoringApp");
        if (IsWithin(directory.FullName, contentRoot.FullName) ||
            (checkout.Parent is not null && IsWithin(directory.FullName, checkout.FullName)) ||
            (environment.WebRootPath is { } webRoot && IsWithin(directory.FullName, webRoot)) ||
            IsWithin(directory.FullName, storage) || IsWithin(Path.GetFullPath(storage), directory.FullName))
        {
            throw new InvalidOperationException("Configure Authentication:KeyDirectory outside the checkout, web root and generation storage.");
        }

        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (OperatingSystem.IsWindows())
        {
            directory.Create();
        }
        else
        {
            Directory.CreateDirectory(directory.FullName, privateDirectory);
            if ((File.GetUnixFileMode(directory.FullName) & ~privateDirectory) != 0)
            {
                throw new InvalidOperationException("Authentication:KeyDirectory must be accessible only to the backend user.");
            }
        }

        return directory;
    }

    private static bool IsWithin(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative);
    }
}
