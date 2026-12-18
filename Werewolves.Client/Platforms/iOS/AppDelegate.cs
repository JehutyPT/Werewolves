using Foundation;
using UIKit;

namespace Werewolves.Client
{
    [Register("AppDelegate")]
    public class AppDelegate : MauiUIApplicationDelegate
    {
        private UIView? _snapshotCover;

        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

        public override void OnResignActivation(UIApplication application)
        {
            base.OnResignActivation(application);

            // Cover the window before iOS takes its app-switcher snapshot.
            if (Window is { } window && _snapshotCover is null)
            {
                _snapshotCover = new UIView(window.Bounds)
                {
                    BackgroundColor = UIColor.Black,
                    AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                    UserInteractionEnabled = false
                };
                window.AddSubview(_snapshotCover);
            }
        }

        public override void OnActivated(UIApplication application)
        {
            base.OnActivated(application);

            _snapshotCover?.RemoveFromSuperview();
            _snapshotCover?.Dispose();
            _snapshotCover = null;
        }
    }
}
