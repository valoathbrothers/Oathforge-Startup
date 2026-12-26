using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

// Invoke the compiled public DLL. All names and file attributes are synthetic.
// These tests do not initialize the game, Chainloader, or any plugin instance.
internal static class InventoryTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Header = "Oathforge plugin inventory 1";
    private static readonly Guid A = new Guid("1e3996aa-e1bf-4b81-8ef4-2816bdfc0253");
    private static readonly Guid B = new Guid("28660214-21d8-4e4e-8b66-0ac124c72b1c");
    private static Type index;
    private static string folder, file, root;
    private static int count;

    private static void Require(bool ok, string note)
    {
        if (!ok) throw new InvalidOperationException(note);
        ++count;
    }
    private static object Fresh()
    {
        return Activator.CreateInstance(index, Flags, null, new object[] { root }, null);
    }
    private static void Add(object state, string path, Guid id, long size = 11, long stamp = 33)
    {
        index.GetMethod("Record", Flags).Invoke(state, new object[] { path, size, stamp, id });
    }
    private static string Write(object state)
    {
        return (string)index.GetMethod("Commit", Flags).Invoke(state, new object[] { folder });
    }
    private static void RequireCounts(object state, int added, int changed, int removed, int kept, int unknown = 0)
    {
        string expected = "Plugin inventory added=" + added + " updated=" + changed + " removed=" +
            removed + " unchanged=" + kept + " unrecognized=" + unknown;
        Require(Write(state) == expected, "Change counters");
        Require(Directory.EnumerateFiles(folder).Count() == 1, "Unexpected side file");
    }
    private static void Refused(object state, string before)
    {
        string status = Write(state);
        Require(status.StartsWith("Plugin inventory incomplete") || status.StartsWith("Plugin inventory unavailable"), "Expected refusal");
        Require(File.ReadAllText(file, Encoding.ASCII) == before, "Should preserve existing inventory");
        Require(Directory.EnumerateFiles(folder).Count() == 1, "Unexpected temporary file");
    }
    private static void Exercise()
    {
        string a = Path.Combine(root, "Sample.dll");
        string b = Path.Combine(root, "Example.dll");
        var first = Fresh();
        Add(first, a, A);
        Add(first, b, B);
        RequireCounts(first, 2, 0, 0, 0);
        string original = File.ReadAllText(file, Encoding.ASCII);
        string[] lines = File.ReadAllLines(file, Encoding.ASCII);
        Require(lines.Length == 3 && lines[0] == Header, "Header");
        Require(lines.Skip(1).All(l => Regex.IsMatch(l, "^[0-9A-F]{64} [0-9A-F]{64}$")), "Unexpected data");
        Require(!original.Contains("Sample") && !original.Contains(root), "Raw names recorded");
        object next = Fresh();
        Add(next, b.ToLowerInvariant(), B);
        Add(next, a, A);
        var stamp = File.GetLastWriteTimeUtc(file);
        RequireCounts(next, 0, 0, 0, 2);
        Require(File.GetLastWriteTimeUtc(file) == stamp && File.ReadAllText(file, Encoding.ASCII) == original, "Unchanged snapshot rewritten");
        next = Fresh();
        Add(next, a, B);
        Add(next, b, B, 12);
        RequireCounts(next, 0, 2, 0, 0);
        next = Fresh();
        Add(next, a, B, 11, 34);
        RequireCounts(next, 0, 1, 1, 0);
        next = Fresh();
        Add(next, b, Guid.Empty);
        RequireCounts(next, 1, 0, 1, 0, 1);

        string good = File.ReadAllText(file, Encoding.ASCII);
        next = Fresh();
        Add(next, a, A);
        Add(next, a.ToLowerInvariant(), A);
        Refused(next, good);
        next = Fresh();
        Add(next, root + "-other\\Example.dll", A);
        Refused(next, good);
        next = Fresh();
        for (int i = 0; i <= 4096; ++i) Add(next, Path.Combine(root, i + ".dll"), A);
        Refused(next, good);

        next = Fresh();
        Add(next, a, A);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Require(Write(next).StartsWith("Plugin inventory unavailable"), "Busy inventory");
        Require(File.ReadAllText(file, Encoding.ASCII) == good, "Busy inventory changed");
        foreach (string invalid in new[] { "", "garbage", Header + "\r\nshort", original + lines[1] + "\r\n",
            original + new string('g', 64) + " " + new string('F', 64), new string('A', 550000) })
        {
            File.WriteAllText(file, invalid, Encoding.ASCII);
            Refused(next, invalid);
        }
        File.Delete(file);
        RequireCounts(next, 1, 0, 0, 0);
    }
    private static void Main(string[] args)
    {
        index = Assembly.LoadFrom(args[0]).GetType("Oathforge.UpdateIndex", true);
        folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "inventory-" + Guid.NewGuid().ToString("N"));
        root = Path.Combine(folder, "plugins");
        file = Path.Combine(folder, "OathforgePublic-plugins.v1");
        if (Directory.Exists(folder)) throw new IOException("Scratch path in use");
        Directory.CreateDirectory(folder);
        try { Exercise(); }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
            Directory.Delete(folder, false);
        }
        Console.WriteLine("Compiled inventory checks passed " + count);
    }
}
