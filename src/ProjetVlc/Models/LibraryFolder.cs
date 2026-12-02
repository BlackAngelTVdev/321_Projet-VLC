namespace ProjetVlc.Models;

// A folder remembered between runs. Exists is re-checked on every scan so a
// renamed or unplugged folder can be reported and repaired from Settings.
public sealed record LibraryFolder(string Path, bool Exists)
{
    public bool IsMissing => !Exists;

    public string StatusHint => "Dossier introuvable — les morceaux des autres dossiers restent indexés.";
}
