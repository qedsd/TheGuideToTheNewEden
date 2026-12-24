namespace TheGuideToTheNewEden.Core.Models.GamePreviews
{
    /// <summary>
    /// 多开预览中角色名叠加层的锚点位置（全局设置）。
    /// 前三个属于「上面」一组：角色名在上，战略信息向下展开；
    /// 后三个属于「下面」一组：角色名在下，战略信息在其上方并向上展开。
    /// </summary>
    public enum PreviewNamePosition
    {
        TopLeft = 0,
        TopCenter = 1,
        TopRight = 2,
        BottomLeft = 3,
        BottomCenter = 4,
        BottomRight = 5,
    }

    /// <summary>
    /// <see cref="PreviewNamePosition"/> 的归一化与分组辅助。
    /// <para>Core 是 netstandard2.1（C# 8），不要在这里引入 WPF 类型。</para>
    /// </summary>
    public static class PreviewNamePositionHelper
    {
        /// <summary>可选位置数量（下拉框的选项数）。</summary>
        public const int Count = 6;

        /// <summary>把越界值（例如旧配置里被手改成 99）归一成左上，绝不把异常值传给布局。</summary>
        public static PreviewNamePosition Normalize(int value)
        {
            return value >= 0 && value < Count
                ? (PreviewNamePosition)value
                : PreviewNamePosition.TopLeft;
        }

        public static PreviewNamePosition Normalize(PreviewNamePosition position)
            => Normalize((int)position);

        /// <summary>是否属于下方一组（左下 / 下面居中 / 右下）。</summary>
        public static bool IsBottom(PreviewNamePosition position)
        {
            var value = (int)Normalize(position);
            return value >= (int)PreviewNamePosition.BottomLeft;
        }

        /// <summary>
        /// 横向槽位：0 = 左，1 = 居中，2 = 右。上、下两组共用这个顺序。
        /// </summary>
        public static int GetHorizontalSlot(PreviewNamePosition position)
            => (int)Normalize(position) % 3;
    }
}
