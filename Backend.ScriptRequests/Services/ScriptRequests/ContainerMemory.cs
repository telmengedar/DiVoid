using System.Globalization;

namespace Backend.Services.ScriptRequests;

/// <summary>Reads the memory limit of the container and what can not be freed of it (cgroup v2).</summary>
public static class ContainerMemory {
    const string Group = "/sys/fs/cgroup";

    /// <summary>The limit in bytes, null without one.</summary>
    /// <returns>The limit.</returns>
    public static long? Limit() {
        string file = Path.Combine(Group, "memory.max");
        return File.Exists(file) && long.TryParse(File.ReadAllText(file), CultureInfo.InvariantCulture, out long limit) ? limit : null;
    }

    /// <summary>The bytes held which the kernel can not reclaim.</summary>
    /// <returns>Anonymous, shared and kernel memory.</returns>
    public static long Held() => File.ReadLines(Path.Combine(Group, "memory.stat"))
        .Select(line => line.Split(' '))
        .Where(parts => parts[0] is "anon" or "shmem" or "kernel")
        .Sum(parts => long.Parse(parts[1], CultureInfo.InvariantCulture));
}
