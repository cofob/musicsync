import Foundation

/// Songs that have a preset of their own. Every automatic choice takes it while such a song plays
/// (`PresetCycler.Options.preferred`).
public enum SongPresets {
    static let caramelldansen = "Caramelldansen"

    /// The name of the preset for a song with these texts: its title, album and artist.
    public static func name(for texts: [String?]) -> String? {
        texts.contains { $0?.range(of: caramelldansen, options: .caseInsensitive) != nil } ? caramelldansen : nil
    }
}
