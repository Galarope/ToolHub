namespace ToolHub.Core;

/// <summary>Personnalisation du menu latéral : favoris (dans l'ordre choisi) et outils masqués.</summary>
public static class NavPrefs
{
    /// <summary>Pages qui restent toujours dans le menu.</summary>
    public static bool CanHide(string key) => key is not ("dashboard" or "settings");

    private static GeneralSettings G => App.Settings.General;

    public static bool IsFavorite(string key) => G.FavoriteTools.Contains(key);
    public static bool IsHidden(string key) => G.HiddenTools.Contains(key);

    /// <summary>Un favori est toujours affiché.</summary>
    public static void SetFavorite(string key, bool favorite)
    {
        if (favorite)
        {
            G.HiddenTools.Remove(key);
            if (!G.FavoriteTools.Contains(key)) G.FavoriteTools.Add(key);
        }
        else G.FavoriteTools.Remove(key);
    }

    /// <summary>Un outil masqué quitte aussi les favoris.</summary>
    public static void SetHidden(string key, bool hidden)
    {
        if (hidden && !CanHide(key)) return;
        if (hidden)
        {
            G.FavoriteTools.Remove(key);
            if (!G.HiddenTools.Contains(key)) G.HiddenTools.Add(key);
        }
        else G.HiddenTools.Remove(key);
    }

    /// <summary>Déplace un favori vers le haut (-1) ou le bas (+1).</summary>
    public static void MoveFavorite(string key, int delta)
    {
        int i = G.FavoriteTools.IndexOf(key), j = i + delta;
        if (i < 0 || j < 0 || j >= G.FavoriteTools.Count) return;
        G.FavoriteTools.Move(i, j);
    }

    public static void Reset()
    {
        G.FavoriteTools.Clear();
        G.HiddenTools.Clear();
        G.CompactNav = false;
    }
}
