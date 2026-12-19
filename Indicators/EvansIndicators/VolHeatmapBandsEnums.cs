#region Using declarations
using System;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
	public enum HeatmapProfilePeriod
	{
		Sessions	= 0,
		Bars		= 1,
		Weeks		= 2,
		Months		= 3,
		Composite	= 4
	}

	public enum HeatmapComposeBy
	{
		DaysBack			= 0,
		WeeksBack			= 1,
		MonthsBack			= 2,
		StartDate			= 3,
		Chart				= 4,
		VisibleScreenRange	= 5,
		SessionsBack		= 6
	}
}
