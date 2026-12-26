using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Audio;
using Deviant.Formats.Audio.Model;

namespace Deviant.Browser;

public sealed record SharedAudioEvents(string Bank, string Category, int EventCount, IReadOnlyList<string> Names);

public sealed partial class AudioExplorerSession
{
    // An event belongs to its declaring bank. A shared Wwise ID alone does
    // not establish that another bank plays the same bytes.
    public async Task<IReadOnlyList<SharedAudioEvents>> FindSharedEventsAsync(
        AudioExplorerRow row, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!row.SelectedSourceVerified || row.SourceMedia is not { } selected ||
            selected.Identity != row.Identity || selected.BankKey.Length == 0 || selected.EventKeys.Count != 0 ||
            row.Descriptor.Revision != new SourceRevision(Snapshot.IndexContentId, Snapshot.PhysicalSourceStamp) ||
            !Comparable(selected) || !IsEnrichmentComplete) return [];

        using var owner = AcquireSharedFeatureStore();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, owner.SourceCancellation);
        var token = linked.Token;
        return await Task.Run(async () =>
        {
            var page = owner.Store.ReadLinkedFeaturePage<AudioBrowseSummary, MediaEntry>(BrowseScope,
                new(Search: $"0x{selected.Id:X8}", Family: AssetFamily, Limit: 32), token: token);
            if (page is null || !ValidBrowseSummary(page.Head)) return Array.Empty<SharedAudioEvents>();
            var matches = new List<SharedAudioEvents>();
            using var verification = new AudioMetadataVerifier(Snapshot).CreateLease();
            string? digest = null;
            long remaining = 64L * 1024 * 1024;
            foreach (var candidate in page.Rows)
            {
                token.ThrowIfCancellationRequested();
                var media = candidate.Feature;
                if (media.Id != selected.Id || media.BankKey.Length == 0 || media.BankKey == selected.BankKey ||
                    media.Identity != candidate.Asset.Identity || candidate.Asset.Revision != row.Descriptor.Revision ||
                    !Comparable(media) || media.Slice.Length != selected.Slice.Length ||
                    media.EventKeys.Count == 0 && media.Category == selected.Category) continue;
                var cost = media.Slice.Length * (digest is null ? 2 : 1);
                if (cost > remaining) break;
                remaining -= cost;
                digest ??= await VerifiedDigestAsync(selected).ConfigureAwait(false);
                if (digest != await VerifiedDigestAsync(media).ConfigureAwait(false)) continue;
                var names = media.Names.Where(AudioMediaNaming.IsEventLabel)
                    .Where(name => name.Source != candidate.Asset.Identity.Key)
                    .Select(name => name.Text).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                matches.Add(new(media.BankName, media.Category, media.EventKeys.Distinct(StringComparer.Ordinal).Count(), names));
            }
            token.ThrowIfCancellationRequested();
            return matches.ToArray();

            async Task<string> VerifiedDigestAsync(MediaEntry media)
            {
                await verification.VerifyMediaAsync(media, token).ConfigureAwait(false);
                var source = PinMediaSource(media);
                using var index = source.IndexHandle;
                using var volume = source.VolumeHandle;
                var hash = await HashSliceAsync(volume, media.Slice.Offset, media.Slice.Length, null, token).ConfigureAwait(false);
                var provider = new FileRevisionProvider();
                SourceIdentity.EnsureUnchanged(provider, volume, source.Volume.FilePath, source.Volume.Stamp);
                SourceIdentity.EnsureUnchanged(provider, index, Snapshot.IndexPath, Snapshot.IndexStamp);
                return hash;
            }
        }, token).ConfigureAwait(false);
    }

    private static bool Comparable(MediaEntry media) =>
        media.Slice.Length <= 32L * 1024 * 1024 && MediaPolicy.CanConvert(media) &&
        media.State is MediaState.CompleteEmbedded or MediaState.CompleteExternal &&
        media.MetadataReadCoverageComplete && media.MetadataReadDigests.Count > 0;
}
