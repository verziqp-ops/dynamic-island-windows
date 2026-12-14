using System.IO;

namespace DynamicIsland.Services;

internal static class BatchRename
{
    internal sealed record Entry(string Source, string Destination);

    public static IReadOnlyList<Entry> Plan(IEnumerable<string> paths, string prefix, string suffix, string extension)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new List<Entry>();
        var forcedExtension = extension.Trim().TrimStart('.');
        foreach (var source in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = prefix + Path.GetFileNameWithoutExtension(source) + suffix
                + (forcedExtension.Length == 0 ? Path.GetExtension(source) : "." + forcedExtension);

            if (name.Length == 0 || name.Length > 255 || name.EndsWith('.') || name.EndsWith(' ')
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || ReservedDeviceName(name))
                throw new InvalidOperationException(L.F("Недопустимое имя: {0}", name));

            var destination = Path.Combine(Path.GetDirectoryName(source)!, name);
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(source, destination, StringComparison.Ordinal))
                    throw new InvalidOperationException(L.F("Меняется только регистр имени: {0}", name));
                continue;
            }

            if (!used.Add(destination) || Path.Exists(destination))
                throw new IOException(L.F("Имя уже занято: {0}", destination));
            plan.Add(new(source, destination));
        }
        return plan;
    }

    private static bool ReservedDeviceName(string name)
    {
        var stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]));
    }

    public static IReadOnlyList<string> Execute(IReadOnlyList<Entry> plan)
    {
        var completed = new Stack<Entry>();
        var errors = new List<string>();
        foreach (var entry in plan)
        {
            try
            {
                File.Move(entry.Source, entry.Destination);
                completed.Push(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(L.F("Не удалось переименовать {0}: {1}", entry.Source, ex.Message));
                while (completed.TryPop(out var moved))
                {
                    try { File.Move(moved.Destination, moved.Source); }
                    catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                    {
                        errors.Add(L.F("Проверьте файл {0}: не удалось восстановить имя {1}.", moved.Destination, moved.Source));
                    }
                }
                break;
            }
        }
        return errors;
    }
}
