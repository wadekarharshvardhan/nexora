using System.Globalization;
using System.Reflection;

namespace Nexora.Data.Migrations;

/// <summary>
/// Represents a single versioned SQL migration script.
/// </summary>
public sealed record DatabaseMigration(int Version, string Name, string Sql);

/// <summary>
/// Loads embedded numbered SQL migration scripts from the Nexora.Data assembly.
/// </summary>
public static class EmbeddedMigrationProvider
{
    private const string MigrationNamespaceMarker = ".Migrations.";

    public static IReadOnlyList<DatabaseMigration> LoadMigrations()
    {
        Assembly assembly = typeof(EmbeddedMigrationProvider).Assembly;
        List<DatabaseMigration> migrations = [];

        foreach (string resourceName in assembly.GetManifestResourceNames())
        {
            int markerIndex = resourceName.IndexOf(MigrationNamespaceMarker, StringComparison.Ordinal);
            if (markerIndex < 0 || !resourceName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string fileName = resourceName[(markerIndex + MigrationNamespaceMarker.Length)..];
            int underscoreIndex = fileName.IndexOf('_', StringComparison.Ordinal);
            if (underscoreIndex <= 0)
            {
                continue;
            }

            string versionPart = fileName[..underscoreIndex];
            if (!int.TryParse(versionPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int version))
            {
                continue;
            }

            string name = Path.GetFileNameWithoutExtension(fileName[(underscoreIndex + 1)..]);

            using Stream? stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                continue;
            }

            using StreamReader reader = new(stream);
            string sql = reader.ReadToEnd();
            migrations.Add(new DatabaseMigration(version, name, sql));
        }

        migrations.Sort(static (left, right) => left.Version.CompareTo(right.Version));
        return migrations;
    }
}
