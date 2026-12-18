namespace WheelWizard.ApplicationData;

/// <summary>Moves Wheel Wizard's data folder somewhere else, asking and reporting along the way.</summary>
public interface IApplicationDataRelocation
{
    /// <summary>
    /// Lets the user pick a new data folder and moves everything there. <paramref name="setBusy"/> is told while
    /// files move. Returns whether the data folder moved.
    /// </summary>
    Task<bool> ChangeAsync(Action<bool>? setBusy = null);

    /// <summary>Moves the data folder to <paramref name="targetPath"/> once the user confirms it.</summary>
    Task<bool> MoveAsync(string targetPath, Action<bool>? setBusy = null);
}
