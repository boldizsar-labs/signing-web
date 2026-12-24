namespace DirectSigner.Web;

/// <summary>
/// Marker for the shared UI strings. The Hungarian text is the key; Resources/SharedResource.en.resx holds English.
/// </summary>
public sealed class SharedResource
{
    public const string HungarianCulture = "hu";
    public const string EnglishCulture = "en";

    /// <summary>Strings the scripts in wwwroot/js use; the layout renders their translations as window.dsText.</summary>
    public static readonly string[] ScriptKeys =
    [
        "Kész",
        "Sikertelen",
        "Aláírás alatt",
        "Várakozik",
        "Megszakítva",
        "Függőben",
        "Sikeres próba! A helyi aláíró program és a tanúsítvány megfelelően működik.",
        "A próba sikertelen volt.",
        "Az aláírás még nem indult el ({0} / {1}. lépés). Kattintson az „Aláírás indítása” gombra a helyi aláíró program megnyitásához.",
        "Az aláírási link lejárt vagy nem elérhető. Kérjen új linket a „Link újrakérése” gombbal.",
        "Az időbélyeg- vagy visszavonási szolgáltatás jelenleg késik. A hitelesítés a háttérben befejeződik, és az Előzmények menüpontban lesz letölthető.",
        "Feldolgozás alatt, kérjük várjon...",
        "Személyes aláírás jóváhagyása:",
        "A helyi aláíró program <strong>{0} alkalommal</strong> fog elindulni",
        " (PDF-ek egy kötegben, nem-PDF fájlok külön lépésben)",
        ". e-Szignó mTKSZ használata esetén a telefonján minden egyes dokumentumot / konténert külön jóvá kell hagynia.",
        "Dokumentumok hitelesítése ({0} db)",
        "Egy menetben legfeljebb {0} fájl tölthető fel.",
        "A(z) „{0}” mérete meghaladja a(z) {1} MB korlátot.",
        "Feltöltés...",
        "Sikertelen feltöltés: {0}",
        "Egyéb",
        "Eltávolítás",
        "Hálózati hiba a(z) „{0}” feltöltése közben."
    ];
}
