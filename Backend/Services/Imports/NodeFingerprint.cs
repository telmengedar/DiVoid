using System.Security.Cryptography;
using System.Text;
using Backend.Models.Nodes;

namespace Backend.Services.Imports;

/// <summary>
/// checksum over the stored fields of a node
/// </summary>
public static class NodeFingerprint {

    /// <summary>
    /// checksum over every stored field but the vector, with the type by name
    /// </summary>
    /// <param name="node">node with its content</param>
    /// <param name="type">name of its type, null for none</param>
    /// <returns>sha-256 as hex</returns>
    public static string Of(Node node, string type) {
        using MemoryStream data = new();
        using (BinaryWriter writer = new(data, Encoding.UTF8, true)) {
            writer.Write(node.Id);
            Text(writer, type);
            Text(writer, node.Name);
            Text(writer, node.Status);
            Number(writer, node.Severity);
            Text(writer, node.Refinement);
            Text(writer, node.Substance);
            Number(writer, node.RootNodeId);
            writer.Write(node.X);
            writer.Write(node.Y);
            writer.Write((int)node.Access);
            writer.Write(node.SkipEmbedding);
            writer.Write(node.OwnerId);
            Number(writer, node.OrganizationId);
            writer.Write(node.Created.Ticks);
            writer.Write(node.LastUpdate.Ticks);
            Text(writer, node.ContentType);
            Text(writer, node.Content == null ? null : Convert.ToHexString(SHA256.HashData(node.Content)));
        }

        return Convert.ToHexString(SHA256.HashData(data.ToArray()));
    }

    static void Text(BinaryWriter writer, string value) {
        writer.Write(value != null);
        if (value != null)
            writer.Write(value);
    }

    static void Number(BinaryWriter writer, long? value) {
        writer.Write(value.HasValue);
        if (value.HasValue)
            writer.Write(value.Value);
    }
}
