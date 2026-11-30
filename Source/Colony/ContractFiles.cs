using System.IO;

namespace WaylithMinds.Colony;

internal static class ContractFiles
{
    internal static byte[] Read(string path)
    {
        byte[] raw = File.ReadAllBytes(path);
        var normalized = new MemoryStream(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == (byte)'\r' && i + 1 < raw.Length && raw[i + 1] == (byte)'\n')
            {
                continue;
            }
            normalized.WriteByte(raw[i]);
        }
        return normalized.ToArray();
    }
}
