using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoteFusion.Core.Entities;

namespace NoteFusion.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="Transcription"/>. The <c>MusicalKey</c> value object is flattened into columns;
/// the note list is an owned collection (its own table). Solfa is never persisted — it is derived
/// from the note list and the key on render, so a key override is a pure re-label (F-03).
/// </summary>
public sealed class TranscriptionConfiguration : IEntityTypeConfiguration<Transcription>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Transcription> builder)
    {
        builder.ToTable("transcriptions");

        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();

        builder.Property(t => t.UserId).IsRequired();
        builder.Property(t => t.Title).HasMaxLength(200).IsRequired();
        builder.Property(t => t.CreatedAtUtc).IsRequired();
        builder.Property(t => t.TempoBpm).IsRequired();
        builder.Property(t => t.TimeSignature).HasMaxLength(10).IsRequired();
        builder.Property(t => t.MusicXml).IsRequired();
        builder.Property(t => t.OverallConfidence).IsRequired();
        builder.Property(t => t.SourceJobId).HasMaxLength(100);
        builder.HasIndex(t => t.SourceJobId); // the activity log's "was it saved?"
        // Filed by the server the moment its job finished; unopened until the person opens or renames it.
        builder.Property(t => t.SavedAutomatically).HasDefaultValue(false);
        builder.Property(t => t.Unlocked).HasDefaultValue(false);
        builder.Property(t => t.Access).HasDefaultValue(Core.Enums.SongAccess.Legacy);
        builder.Property(t => t.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(t => t.Lyrics).HasColumnName("lyrics").IsRequired().HasDefaultValue(string.Empty);
        builder.Property(t => t.PartsMusicXml).HasColumnName("parts_music_xml");
        builder.Property(t => t.ShareToken).HasColumnName("share_token").HasMaxLength(64);
        builder.Property(t => t.SharedAtUtc).HasColumnName("shared_at_utc");
        builder.Property(t => t.ShareViews).HasColumnName("share_views").HasDefaultValue(0);
        builder.HasIndex(t => t.ShareToken).IsUnique();
        builder.Property(t => t.Folder).HasColumnName("folder").HasMaxLength(Transcription.FolderMaxLength);
        builder.HasIndex(t => new { t.UserId, t.Folder });
        builder.Property(t => t.HymnSlug).HasColumnName("hymn_slug").HasMaxLength(200);
        builder.Property(t => t.HymnTitle).HasColumnName("hymn_title").HasMaxLength(300);
        builder.Property(t => t.HymnUrl).HasColumnName("hymn_url").HasMaxLength(500);
        builder.Property(t => t.HymnCredit).HasColumnName("hymn_credit").HasMaxLength(Transcription.HymnCreditMaxLength);
        builder.Property(t => t.Artist).HasColumnName("artist").HasMaxLength(Transcription.ArtistMaxLength);

        // The choir's shared library. A choir that goes (its director's account deleted) takes the sheets out
        // of its library, never the sheets themselves.
        builder.Property(t => t.ChoirId).HasColumnName("choir_id");
        builder.HasOne<Choir>().WithMany().HasForeignKey(t => t.ChoirId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(t => t.ChoirId);

        // The four parts are read and written whole, never queried into, so one JSON column
        // beats four more owned tables.
        builder.Property(t => t.Parts)
            .HasColumnName("parts_json")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonOptions),
                v => JsonSerializer.Deserialize<Dictionary<string, List<NoteEvent>>>(v, JsonOptions),
                new ValueComparer<Dictionary<string, List<NoteEvent>>?>(
                    (a, b) => PartsEqual(a, b),
                    v => PartsHash(v),
                    v => v == null ? null : v.ToDictionary(kv => kv.Key, kv => kv.Value.ToList())));

        // The chords likewise: read and written whole, and only pitch classes — the symbols and solfa
        // are named from the key on every read.
        builder.Property(t => t.Chords)
            .HasColumnName("chords_json")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonOptions),
                v => JsonSerializer.Deserialize<List<ChordEvent>>(v, JsonOptions),
                new ValueComparer<List<ChordEvent>?>(
                    (a, b) => ReferenceEquals(a, b) || (a != null && b != null && a.SequenceEqual(b)),
                    v => v == null ? 0 : v.Aggregate(0, (hash, c) => HashCode.Combine(hash, c)),
                    v => v == null ? null : v.ToList()));

        // The recording the sheet came from: its beat clock, whether it was a pasted link, how far the sheet has been
        // transposed from it, and (an upload's only) the backing kept in the file store under an unguessable name.
        // Old rows: no clock, not a link, as heard, no backing.
        builder.Property(t => t.BeatOriginSec).HasColumnName("beat_origin_sec");
        builder.Property(t => t.BeatTimesSec)
            .HasColumnName("beat_times_json")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonOptions),
                v => JsonSerializer.Deserialize<List<double>>(v, JsonOptions),
                new ValueComparer<List<double>?>(
                    (a, b) => a == null ? b == null : b != null && a.SequenceEqual(b),
                    v => v == null ? 0 : v.Aggregate(0, (hash, x) => HashCode.Combine(hash, x)),
                    v => v == null ? null : v.ToList()));
        builder.Property(t => t.FromLink).HasColumnName("from_link").HasDefaultValue(false);
        builder.Property(t => t.TransposedBy).HasColumnName("transposed_by").HasDefaultValue(0);
        builder.Property(t => t.BackingKey).HasColumnName("backing_key").HasMaxLength(Transcription.BackingKeyMaxLength);
        builder.Ignore(t => t.HasBacking);
        // The practice groove, its own file beside the backing (deleted with the sheet).
        builder.Property(t => t.GrooveKey).HasColumnName("groove_key").HasMaxLength(Transcription.BackingKeyMaxLength);
        builder.Property(t => t.GrooveFeel).HasColumnName("groove_feel").HasMaxLength(MusicGroove.FeelTextMaxLength);
        builder.Property(t => t.GrooveBars).HasColumnName("groove_bars");
        builder.Property(t => t.GrooveBpm).HasColumnName("groove_bpm");

        // Movable-do key as flattened columns on the same table.
        builder.OwnsOne(t => t.Key, key =>
        {
            key.Property(k => k.TonicPitchClass).HasColumnName("key_tonic_pitch_class").IsRequired();
            key.Property(k => k.Mode).HasColumnName("key_mode").HasConversion<string>().HasMaxLength(10).IsRequired();
            key.Property(k => k.Confidence).HasColumnName("key_confidence").IsRequired();
        });
        builder.Navigation(t => t.Key).IsRequired();

        // The note list is the source of truth for both notation views; store it as an owned collection.
        builder.OwnsMany(t => t.Notes, notes =>
        {
            notes.ToTable("transcription_notes");
            notes.WithOwner().HasForeignKey("TranscriptionId");
            notes.Property<int>("Id");
            notes.HasKey("Id");
            notes.Property(n => n.PitchMidi).IsRequired();
            notes.Property(n => n.StartBeat).IsRequired();
            notes.Property(n => n.DurationBeats).IsRequired();
            notes.Property(n => n.Confidence).IsRequired();
        });
        builder.Navigation(t => t.Notes).UsePropertyAccessMode(PropertyAccessMode.Field);
    }

    private static bool PartsEqual(
        Dictionary<string, List<NoteEvent>>? a,
        Dictionary<string, List<NoteEvent>>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        foreach (var (key, listA) in a)
        {
            if (!b.TryGetValue(key, out var listB) || !listA.SequenceEqual(listB))
                return false;
        }
        return true;
    }

    private static int PartsHash(Dictionary<string, List<NoteEvent>>? parts)
    {
        if (parts is null) return 0;
        var hash = new HashCode();
        foreach (var (key, list) in parts.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            hash.Add(key, StringComparer.Ordinal);
            foreach (var note in list)
                hash.Add(note);
        }
        return hash.ToHashCode();
    }
}
