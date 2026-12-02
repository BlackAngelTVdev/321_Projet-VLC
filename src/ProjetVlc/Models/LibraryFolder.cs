namespace ProjetVlc.Models;

// A folder remembered between runs. Exists is re-checked on every scan so a
// renamed or unplugged folder can be reported and repaired from Settings.
public sealed record LibraryFolder(string Path, bool Exists)
{
    public bool IsMissing => !Exists;

    // The mockup only offers "Corriger" on a missing folder, so the remove
    // button is bound to this instead of an inverted condition.
    public bool IsPresent => Exists;

    public string StatusHint => "Dossier introuvable — les morceaux des autres dossiers restent indexés.";
}
