namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// A transcription's tonic solfa as a printable PDF (A4, the lines in a monospaced face so the bars stand under each
/// other), sent in the chat beside the text: Infrastructure's <c>SolfaSheetPdf</c>.
/// </summary>
public interface ISolfaSheetPdf
{
    /// <param name="title">The sheet's name, centred at the top.</param>
    /// <param name="subtitle">"Doh is G · 3/4 · 92 BPM" under it.</param>
    /// <param name="lines">The solfa grid's lines, without its header line.</param>
    byte[] Build(string title, string subtitle, IReadOnlyList<string> lines);
}
