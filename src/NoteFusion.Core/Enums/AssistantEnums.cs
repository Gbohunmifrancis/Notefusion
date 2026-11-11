namespace NoteFusion.Core.Enums;

public enum AssistantTurnStatus { Queued = 0, Running = 1, Answered = 2, Failed = 3 }

/// <summary>Which allowance a turn's credits were held from.</summary>
public enum AssistantCreditPool { Free = 0, Pro = 1, Bought = 2 }

public enum AssistantProposalStatus { Offered = 0, Applied = 1, Dismissed = 2 }
