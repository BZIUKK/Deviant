using System.Numerics;
using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

/// <summary>Transforms a single verified rendered occurrence, not the source NODE or scene hierarchy.</summary>
internal static class SceneOccurrencePreview
{
    internal static RenderOccurrence? FindLeaf(RenderAssetSnapshot source, string key)
    {
        if (source.IncompletePreviewReason is not null || source.SourceExtents.Count == 0) return null;
        var matches = source.Occurrences.Where(row => row.Key == key).Take(2).ToArray();
        if (matches is not [var occurrence] || occurrence.PlacementOrigin != RenderPlacementOrigin.SceneOccurrence ||
            occurrence.InstancePath.Count == 0 || !source.Meshes.ContainsKey(occurrence.GeometryKey) || !FiniteAffine(occurrence.World)) return null;
        var path = occurrence.InstancePath.Select(identity => identity.Key);
        if (key != string.Join(">", path.Append(occurrence.Entity.Key))) return null;
        var nodeKey = string.Join(">", path.Append(occurrence.Node.Key));
        var nodes = source.Hierarchy.Where(row => row.Key == nodeKey || row.OccurrenceKey == key).Take(2).ToArray();
        if (nodes is not [var node] || node.Key != nodeKey || node.Node != occurrence.Node || node.OccurrenceKey != key ||
            node.World != occurrence.World || !FiniteAffine(node.Local) || source.Hierarchy.Any(row => row.ParentKey == nodeKey) ||
            source.Occurrences.Any(row => row.Key != key && row.Node == occurrence.Node && row.InstancePath.SequenceEqual(occurrence.InstancePath))) return null;
        // A child catalog is separately rendered with an extended owner instance path.
        // This is only a rendered-leaf preview; never claim native subtree completeness.
        return occurrence;
    }

    internal static RenderOccurrence Transform(RenderOccurrence original, Vector3 position, Vector3 rotationDegrees, Vector3 scale)
    {
        if (!FiniteAffine(original.World) || !Finite(position) || !Finite(rotationDegrees) || !Finite(scale) ||
            !Within(position, -10000, 10000) || !Within(rotationDegrees, -360, 360) || !Within(scale, .01f, 100))
            throw new ArgumentException("Use finite positions (-10000 to 10000), rotations (-360 to 360 degrees), and positive scales (0.01 to 100).");
        if (position == Vector3.Zero && rotationDegrees == Vector3.Zero && scale == Vector3.One) return original;
        var radians = rotationDegrees * (MathF.PI / 180f);
        var origin = original.World.Translation;
        // System.Numerics uses row vectors. World axes X, then Y, then Z;
        // scale and rotate about the original world origin, then translate.
        var delta = Matrix4x4.CreateTranslation(-origin) * Matrix4x4.CreateScale(scale) *
            Matrix4x4.CreateRotationX(radians.X) * Matrix4x4.CreateRotationY(radians.Y) *
            Matrix4x4.CreateRotationZ(radians.Z) * Matrix4x4.CreateTranslation(origin + position);
        var world = original.World * delta;
        if (!FiniteAffine(delta) || !FiniteAffine(world)) throw new ArgumentException("The preview transform is not finite and affine.");
        // Transform the existing conservative world AABB, not the geometry or stored NODE.
        var bounds = original.WorldBounds;
        var min = new Vector3(float.PositiveInfinity); var max = new Vector3(float.NegativeInfinity);
        for (int mask = 0; mask < 8; mask++)
        {
            var corner = new Vector3((mask & 1) == 0 ? bounds.Minimum.X : bounds.Maximum.X,
                (mask & 2) == 0 ? bounds.Minimum.Y : bounds.Maximum.Y, (mask & 4) == 0 ? bounds.Minimum.Z : bounds.Maximum.Z);
            var value = Vector3.Transform(corner, delta);
            if (!Finite(value)) throw new ArgumentException("The preview bounds are not finite.");
            min = Vector3.Min(min, value); max = Vector3.Max(max, value);
        }
        return original with { World = world, WorldBounds = new(min, max) };
    }

    internal static bool ValidReplacement(RenderOccurrence original, RenderOccurrence replacement) =>
        replacement == (original with { World = replacement.World, WorldBounds = replacement.WorldBounds }) &&
        FiniteAffine(replacement.World) && Finite(replacement.WorldBounds.Minimum) && Finite(replacement.WorldBounds.Maximum) &&
        replacement.WorldBounds.Minimum.X <= replacement.WorldBounds.Maximum.X &&
        replacement.WorldBounds.Minimum.Y <= replacement.WorldBounds.Maximum.Y &&
        replacement.WorldBounds.Minimum.Z <= replacement.WorldBounds.Maximum.Z;

    private static bool FiniteAffine(Matrix4x4 m) => m.M14 == 0 && m.M24 == 0 && m.M34 == 0 && m.M44 == 1 &&
        Finite(new(m.M11, m.M12, m.M13)) && Finite(new(m.M21, m.M22, m.M23)) &&
        Finite(new(m.M31, m.M32, m.M33)) && Finite(m.Translation) && float.IsFinite(m.GetDeterminant()) && m.GetDeterminant() != 0;
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static bool Within(Vector3 v, float minimum, float maximum) =>
        v.X >= minimum && v.X <= maximum && v.Y >= minimum && v.Y <= maximum && v.Z >= minimum && v.Z <= maximum;
}
