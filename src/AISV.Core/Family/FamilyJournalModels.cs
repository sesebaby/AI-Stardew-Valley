using System;

namespace AISV.Core.Family;

/// <summary>家庭成长手账中单个孩子的只读展示快照。</summary>
public sealed record FamilyKidSnapshot(
	string Key,
	string Name,
	string Stage,
	string StageLabel,
	string PortraitAsset,
	string Specialty,
	string SpecialtyLabel,
	string TraitsSummary,
	int Chats,
	int Plays,
	int Gifts,
	int ClassesWatched,
	int Runaways,
	string PersonaSummary,
	string CornerPropHint);

/// <summary>家庭成长手账中的一条里程碑事件快照。</summary>
public sealed record FamilyMilestoneSnapshot(
	string Id,
	string Kind,
	int Day,
	string Title,
	string Summary,
	string Actor,
	string PolaroidId);

/// <summary>宠物异常状态指向性心里话提醒快照。</summary>
public sealed record FamilyPetAlertSnapshot(
	int Day,
	int Time,
	string PetName,
	string Kind,
	string Text);
