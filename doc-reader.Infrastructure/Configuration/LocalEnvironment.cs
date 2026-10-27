namespace doc_reader.Infrastructure.Configuration;

public static class LocalEnvironment
{
    public static void Load(string path = ".env")
    {
        try
        {
            // Load before building IConfiguration; deployment environment always wins.
            // Only the current directory is considered, never a parent directory.
            DotNetEnv.Env.NoClobber().Load(path);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Dotenv parsing errors may quote the offending line, including credentials.
            throw new ApplicationConfigurationException("Could not load the local .env file. Check its syntax and read permissions. Configuration values are omitted.");
        }
    }
}
