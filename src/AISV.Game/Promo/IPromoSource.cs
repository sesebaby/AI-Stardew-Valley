using AISV.Core.Promo;
using Microsoft.Xna.Framework.Graphics;

namespace AISV.Game.Promo;

/// <summary>
/// 作者作品资料来源：mod 自带的 assets/author.json。
/// </summary>
public interface IPromoSource
{
	/// <summary>有没有可用的资料。</summary>
	bool Available { get; }

	PromoCampaign Campaign { get; }

	/// <summary>内容变了加一。</summary>
	int Version { get; }

	/// <summary>读上次留下的内容（随包的就是读文件）。</summary>
	void LoadCached();

	/// <summary>需要时重新拿一次（随包的什么都不做）。</summary>
	void Refresh(bool force = false);

	/// <summary>画图用（主线程）。没有或读不出来时为空。</summary>
	Texture2D? Texture(string image);
}
