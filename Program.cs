namespace PhantomHaze;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhantomHaze");
        try
        {
            using var privacy = new PrivacySession(root);
            SetupChoices? setup = privacy.Open();
            PhantomUser? requested = null;
            string? sessionLog = null;
            do
            {
                var store = new PhantomUserStore(root, privacy.Policy.Allows(PrivacyFeature.Users));
                var session = store.Open(requested);
                using (session.Lease)
                using (var window = new MainForm(store, session.User, privacy, session.Lease, sessionLog, setup))
                {
                    Application.Run(window);
                    requested = window.NextUser;
                    sessionLog = window.LogForNextUser;
                }
                setup = null;
                RenderedPageSessionData.ClearAll();
                store.FinishSession();
                if (privacy.Changing)
                {
                    privacy.FinishChange();
                    requested = session.User;
                    sessionLog = null;
                }
            } while (requested is not null);
        }
        catch (OperationCanceledException) { /* Windows closed setup before it was completed. */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            MessageBox.Show(ex.Message, "PhantomHaze startup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
