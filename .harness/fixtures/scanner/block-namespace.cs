namespace Ghcp.ScannerCases.Block
{
    public interface IWidget
    {
        void Render();
    }

    public enum WidgetState
    {
        Idle,
        Busy,
    }

    public struct WidgetSize
    {
        public int Width;

        public int Height;
    }

    public class Widget : IWidget
    {
        public void Render()
        {
            WidgetState state = WidgetState.Idle;

            if (state == WidgetState.Busy)
            {
                return;
            }
        }
    }
}
