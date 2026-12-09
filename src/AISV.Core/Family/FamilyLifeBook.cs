using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Storage;

namespace AISV.Core.Family;

/// <summary>家庭大事件类型常量。</summary>
public static class FamilyMilestoneKinds
{
	public const string Specialty = "specialty";

	public const string Outing = "outing";

	public const string Pta = "pta";

	public const string Anniversary = "anniversary";

	public const string Furniture = "furniture";

	public const string PetJoin = "pet_join";

	public const string Dinner = "dinner";
}

/// <summary>家庭成长手账中的一条里程碑（最新在前）。</summary>
public sealed class FamilyMilestone
{
	private string _id = "";
	private string _kind = "";
	private string _title = "";
	private string _summary = "";
	private string _actor = "";
	private string _polaroidId = "";

	public string Id { get => _id; set => _id = value ?? ""; }

	/// <summary>"specialty" | "outing" | "pta" | "anniversary" | "furniture" | "pet_join" | "dinner"。</summary>
	public string Kind { get => _kind; set => _kind = value ?? ""; }

	public int Day { get; set; }

	public string Title { get => _title; set => _title = value ?? ""; }

	public string Summary { get => _summary; set => _summary = value ?? ""; }

	public string Actor { get => _actor; set => _actor = value ?? ""; }

	public string PolaroidId { get => _polaroidId; set => _polaroidId = value ?? ""; }
}

/// <summary>家庭宠物心声/居家小动态（最新在前）。</summary>
public sealed class PetAlertEntry
{
	private string _petName = "";
	private string _kind = "";
	private string _text = "";

	public int Day { get; set; }

	public int Time { get; set; }

	public string PetName { get => _petName; set => _petName = value ?? ""; }

	public string Kind { get => _kind; set => _kind = value ?? ""; }

	public string Text { get => _text; set => _text = value ?? ""; }
}

/// <summary>存档级家庭日常、里程碑与宠物心声手账（family/family_life.json）。</summary>
public sealed class FamilyLifeBook
{
	public const string Path = "family/family_life.json";

	public const int MaxMilestones = 60;

	public const int MaxPetAlerts = 20;

	public static readonly DocumentType<FamilyLifeBook> Doc = new("家庭日常与成长", 1, () => new FamilyLifeBook());

	private List<string> _knownFurnitureIds = new List<string>();
	private List<string> _knownPetIds = new List<string>();
	private List<FamilyMilestone> _milestones = new List<FamilyMilestone>();
	private List<PetAlertEntry> _petAlerts = new List<PetAlertEntry>();

	public List<string> KnownFurnitureIds { get => _knownFurnitureIds; set => _knownFurnitureIds = value ?? new List<string>(); }

	public List<string> KnownPetIds { get => _knownPetIds; set => _knownPetIds = value ?? new List<string>(); }

	public int LastAnniversaryYear { get; set; }

	public int LastWelcomeHomeDay { get; set; } = -1;

	public int LastDinnerDay { get; set; } = -1;

	public List<FamilyMilestone> Milestones { get => _milestones; set => _milestones = value ?? new List<FamilyMilestone>(); }

	public List<PetAlertEntry> PetAlerts { get => _petAlerts; set => _petAlerts = value ?? new List<PetAlertEntry>(); }

	/// <summary>插入一条家庭里程碑（最新在前；非空 Id 自动去重，超出上限截断）。</summary>
	public bool AddMilestone(FamilyMilestone? item, int max = MaxMilestones)
	{
		if (item == null)
		{
			return false;
		}
		item.Id = item.Id.Trim();
		if (item.Id.Length > 0 && Milestones.Any(m => string.Equals(m.Id, item.Id, StringComparison.OrdinalIgnoreCase)))
		{
			return false;
		}
		Milestones.Insert(0, item);
		if (max > 0 && Milestones.Count > max)
		{
			Milestones.RemoveRange(max, Milestones.Count - max);
		}
		return true;
	}

	/// <summary>插入一条宠物动态（最新在前，超出上限截断）。</summary>
	public bool AddPetAlert(PetAlertEntry? alert, int max = MaxPetAlerts)
	{
		if (alert == null || string.IsNullOrWhiteSpace(alert.Text))
		{
			return false;
		}
		PetAlerts.Insert(0, alert);
		if (max > 0 && PetAlerts.Count > max)
		{
			PetAlerts.RemoveRange(max, PetAlerts.Count - max);
		}
		return true;
	}
}
