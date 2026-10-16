using System.Threading;

namespace Bimp.Resolver;

/// <summary>
/// A user facing resolve failure ("This video is private.").
/// </summary>
public class ResolveException : Exception
{
	public ResolveException( string message ) : base( message ) { }
}

/// <summary>
/// What the host learns about a piece of media - shared with everyone through the synced queue item.
/// Contains no stream urls: those are tied to the IP that asked for them, so every client gets its own.
/// </summary>
public sealed class MediaInfo
{
	/// <summary> The extractor that understood the url (<see cref="IExtractor.Key"/>). </summary>
	public string Extractor { get; set; }

	/// <summary> Extractor specific id (YouTube video id, SoundCloud url...). </summary>
	public string Id { get; set; }

	public string Title { get; set; }

	/// <summary> Seconds, 0 if unknown. </summary>
	public float Duration { get; set; }

	public bool AudioOnly { get; set; }

	/// <summary> A YouTube Music link (music.youtube.com): songs, which a player can default to audio only. </summary>
	public bool IsMusic { get; set; }

	/// <summary> The stream is merged into local files by each client - it seeks by reopening at a time. </summary>
	public bool Merged { get; set; }

	/// <summary> A live stream (a Twitch channel...): played near its live edge, no seeking, no duration. </summary>
	public bool IsLive { get; set; }

	/// <summary> Video heights clients can pick, highest first. </summary>
	public List<int> Qualities { get; set; } = new();

	/// <summary> Audio tracks (dubs) clients can pick. Empty when there's no choice. </summary>
	public List<MediaAudioTrack> AudioTracks { get; set; } = new();

	/// <summary> Where to start playing (seconds), from the link (YouTube's <c>t=</c>). 0 = the beginning. </summary>
	public float StartAt { get; set; }

	/// <summary> Caption tracks clients can show. Empty when there are none. </summary>
	public List<MediaCaptionTrack> CaptionTracks { get; set; } = new();
}

/// <summary>
/// What a client wants to play.
/// </summary>
public sealed class StreamRequest
{
	public bool AudioOnly { get; set; }

	/// <summary> The server's bimp_max_height. </summary>
	public int MaxHeight { get; set; } = 720;

	/// <summary> An exact height the client picked, 0 for automatic. </summary>
	public int Height { get; set; }

	/// <summary> Audio language the client picked, null for the original. </summary>
	public string Language { get; set; }

	/// <summary> A resolver client whose urls refused mid-download: re-resolving skips it, its fresh urls pass the probe and die the same way (see <see cref="StreamFile.ClientKey"/>). </summary>
	public string AvoidClient { get; set; }

	/// <summary> A copy of this request that avoids a client whose urls just refused. </summary>
	public StreamRequest Avoiding( string clientKey ) => new() { AudioOnly = AudioOnly, MaxHeight = MaxHeight, Height = Height, Language = Language, AvoidClient = clientKey };
}

public enum StreamKind
{
	/// <summary> A url the engine plays as-is (progressive mp4/webm/mp3). </summary>
	Direct,

	/// <summary> Separate video + audio WebM files, merged locally into segment files. </summary>
	Merge,

	/// <summary> A single audio WebM, re-laid out locally (cues at the end) for audio only playback. </summary>
	Audio,

	/// <summary> A finished HLS playlist (<see cref="StreamPlan.DirectUrl"/>), remuxed locally from a start time. </summary>
	Hls,

	/// <summary> A live stream url (<see cref="StreamPlan.DirectUrl"/>: HLS, MPEG-TS, RTSP), played like a pasted live link. </summary>
	Live,
}

/// <summary>
/// One downloadable file of a stream.
/// </summary>
public sealed class StreamFile
{
	public string Url { get; set; }

	/// <summary> Bytes, 0 if unknown. </summary>
	public long Size { get; set; }

	/// <summary> Extractor specific id of the format (YouTube itag), to find the same file again after a refresh. </summary>
	public string FormatId { get; set; }

	/// <summary> "webm", or "mp4" for a fragmented MP4 (YouTube's AV1). </summary>
	public string Container { get; set; } = "webm";

	/// <summary> The resolver client that minted Url (null off YouTube). Media GETs identify as it, and a refusal re-resolves past it - a dead client's fresh urls pass the probe all the same. </summary>
	public string ClientKey { get; set; }

	/// <summary> Part of a <see cref="StreamPlan.Limited"/> plan: expect the first minute or so, then a refusal. </summary>
	public bool Limited { get; set; }
}

/// <summary>
/// How a client plays a piece of media, resolved on that client.
/// </summary>
public sealed class StreamPlan
{
	public StreamKind Kind { get; set; }
	public StreamFile Video { get; set; }
	public StreamFile Audio { get; set; }

	/// <summary> A video to use instead if <see cref="Video"/> can't be read (the VP9 copy of an AV1 choice). </summary>
	public StreamFile FallbackVideo { get; set; }

	/// <summary>
	/// A video to carry on with once <see cref="Video"/> runs out: YouTube serves its AV1 4K60 to the clients that get it
	/// for only ~88 MB (about a minute), so playback switches to VP9 1440p60 at a keyframe (see WebmSegmenter).
	/// </summary>
	public StreamFile SwitchVideo { get; set; }

	/// <summary> For <see cref="StreamKind.Direct"/>, <see cref="StreamKind.Hls"/> and <see cref="StreamKind.Live"/>. </summary>
	public string DirectUrl { get; set; }

	/// <summary> The client that minted the plan's urls - an AV1 <see cref="Video"/> can come from another one (see <see cref="StreamFile.ClientKey"/>). </summary>
	public string ClientKey { get; set; }

	/// <summary>
	/// Every client that could be reached only serves the start of a file (about the first minute): this is the best of them, played
	/// because that beats nothing. Its files carry <see cref="StreamFile.Limited"/>, so the refusal that comes says so.
	/// </summary>
	public bool Limited { get; set; }
}

/// <summary>
/// Understands one site. Stateless apart from caches, safe to share.
/// </summary>
public interface IExtractor
{
	/// <summary> Short name, used in play tokens ("yt"). </summary>
	string Key { get; }

	bool CanHandle( Uri url );

	/// <summary> Host: title, duration, choices. Throws <see cref="ResolveException"/>. </summary>
	Task<MediaInfo> GetInfoAsync( Uri url, bool audioOnly, CancellationToken ct );

	/// <summary> Client: the files to play. Throws <see cref="ResolveException"/>. </summary>
	Task<StreamPlan> GetStreamsAsync( string id, StreamRequest request, CancellationToken ct );
}

/// <summary> An extractor whose media can have captions: <see cref="MediaInfo.CaptionTracks"/> lists them, this fetches one. </summary>
public interface ICaptionExtractor
{
	/// <summary>
	/// Client: the raw caption file of one track (<see cref="MediaCaptionTrack.Id"/>), for <see cref="Captions.Parse"/>.
	/// Fetched per client because the urls can be tied to the requesting IP. Null when it can't be had.
	/// </summary>
	Task<string> GetCaptionsAsync( string id, string trackId, CancellationToken ct );
}

/// <summary> One video of a playlist. </summary>
public sealed record PlaylistEntry( string Url, string Title, float Duration );

/// <summary> An extractor that can list the videos of a playlist link. </summary>
public interface IPlaylistExtractor
{
	/// <summary> The entries (at most <paramref name="max"/>) if this url is a playlist without a single video picked, else null. </summary>
	Task<List<PlaylistEntry>> GetPlaylistAsync( Uri url, int max, CancellationToken ct );
}
