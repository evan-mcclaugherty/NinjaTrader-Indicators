#region Using declarations
using System;
using System.Collections.Generic;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
#endregion

// Plain C# class — NOT a NinjaScript Indicator, no NinjaScript lifecycle at all — implementing
// the exact same sliding-window, volume-weighted linear regression algorithm as
// VolWLinRegBands/VolWLinRegBandsFeed (same rolling-sum math, same length-mode conversions,
// same session-boundary re-sync). Ported out specifically so a host can drive it directly from
// its own, already-reliable OnBarUpdate, rather than depending on NinjaScript's engine to call
// a separate CHILD Indicator's OnBarUpdate — which repeatedly failed to fire when
// VolWLinRegBandsFeed was constructed headlessly, in more than one hosting context (see
// VolWLinRegBandsDetrended.cs and VolWLinRegChannelStrategy.cs for the investigation history).
//
// Usage: call Update(...) once per bar/tick from the host's own OnBarUpdate (same values the
// host would read from its own Input/Volume/Bars/CurrentBar), then read results via
// GetRegressionValue/GetStdDevValue/GetBandValue/IsRegressionValueReady — identical signatures
// to what VolWLinRegBandsFeed already exposes, so callers barely change.
//
// VolWLinRegBands.cs (the user's original, live indicator) and VolWLinRegBandsFeed.cs are both
// completely untouched by this file — this is purely a new, independent implementation.
namespace NinjaTrader.NinjaScript.Indicators.Evan
{
	public class RegressionCalculator
	{
		public LengthUnit LengthMode = LengthUnit.CalendarDays;
		public int Length = 180;
		public bool VolumeWeighted = false;

		private SessionIterator sessionIterator;
		private readonly List<int> sessionStartBars = new List<int>();

		// Rolling sums for O(1) incremental regression
		private int rollingLength = -1;
		private int lastRollingBar = -1;
		private bool rollingReady;
		private double rollingSumY;
		private double rollingSumXY;
		private double rollingSumY2;
		private double rollingSumW;
		private double rollingSumWX;
		private double rollingSumWXX;
		private double rollingSumWY;
		private double rollingSumWXY;
		private double lastCurrentValue;
		private double lastCurrentWeight;

		// Precomputed constants for the length
		private int cachedLength = -1;
		private double cachedSumX;
		private double cachedSumXX;

		// Window length the full series was last computed with — drives the live drift-rebuild
		// so reloads never shift the trail noticeably.
		private int lastSeriesRebuildLen = -1;

		// Cached regression results per bar
		private int lastCalcBar = -1;
		private double lastRegValue = double.NaN;
		private double lastStdDev = double.NaN;

		// Per-bar arrays (regression value, stddev), absolute-bar-indexed
		private double[] regValues;
		private double[] stdValues;
		private int regArraySize;

		private int currentBar = -1;

		// Call once per bar/tick from the host's own OnBarUpdate.
		//   currentBar       — host's own CurrentBar
		//   bars             — host's own Bars object
		//   input            — host's own Input (or Close) series
		//   volume           — host's own Volume series
		//   time             — host's own Time[0]
		//   isFirstTickOfBar — host's own IsFirstTickOfBar
		//   isRealtime       — host's own State == State.Realtime
		public void Update(int currentBarIn, Bars bars, ISeries<double> input, ISeries<double> volume,
			DateTime time, bool isFirstTickOfBar, bool isRealtime)
		{
			currentBar = currentBarIn;
			EnsureArraySize(currentBar + 1);

			if (sessionIterator == null && bars != null)
				sessionIterator = new SessionIterator(bars);

			// Only ever evaluate a new-session transition at the first tick of a bar — see
			// VolWLinRegBands.cs for why (prevents a tick-flood within one bar from double-
			// appending to sessionStartBars, which SessionsToBarsAtBar relies on).
			if (sessionIterator != null && (isFirstTickOfBar || sessionStartBars.Count == 0))
			{
				bool isNewSession = sessionIterator.IsNewSession(time, isFirstTickOfBar);
				if (isNewSession || sessionStartBars.Count == 0)
				{
					sessionIterator.GetNextSession(time, true);
					sessionStartBars.Add(currentBar);
					// Re-anchor the rolling sums to exact values at each real session boundary —
					// bounds any incremental floating-point drift to at most one session's worth
					// of ticks instead of letting it compound indefinitely.
					rollingReady = false;
				}
			}

			if (currentBar < 1)
				return;

			int length = LengthToBars(Length, bars, currentBar);

			// Live self-heal: as new bars accumulate, the days/sessions→bars conversion slowly
			// drifts away from the length the existing trail was computed with. Once it moves by
			// more than ~0.5% (or after a session-break jump), recompute the entire visible
			// series with the current length — the same thing a reload would do.
			if (isRealtime)
			{
				if (lastSeriesRebuildLen <= 0)
					lastSeriesRebuildLen = length;
				else if (Math.Abs(length - lastSeriesRebuildLen) >= Math.Max(2, lastSeriesRebuildLen / 200))
				{
					lastSeriesRebuildLen = length;
					ResetRollingState();
					RecalculateSeriesForLength(Length, bars, currentBar);
				}
			}

			if (length < 2)
			{
				regValues[currentBar] = double.NaN;
				stdValues[currentBar] = double.NaN;
				return;
			}

			if (currentBar < length - 1)
			{
				regValues[currentBar] = double.NaN;
				stdValues[currentBar] = double.NaN;
				return;
			}

			// Backfill any bars skipped since the last update.
			if (lastCalcBar >= 0 && currentBar > lastCalcBar + 1)
			{
				for (int missed = lastCalcBar + 1; missed < currentBar; missed++)
				{
					if (missed >= regArraySize) continue;
					if (missed < length - 1) continue;
					ComputeRegressionAtBar(missed, length, bars, out double mReg, out double mStd);
					regValues[missed] = mReg;
					stdValues[missed] = mStd;
				}
			}

			ComputeRegression(length, input, volume);
			regValues[currentBar] = lastRegValue;
			stdValues[currentBar] = lastStdDev;
		}

		private void ComputeRegression(int length, ISeries<double> input, ISeries<double> volume)
		{
			double lengthD = length;

			if (length != cachedLength)
			{
				cachedLength = length;
				cachedSumX = lengthD * (lengthD - 1.0) / 2.0;
				cachedSumXX = (lengthD - 1.0) * lengthD * (2.0 * lengthD - 1.0) / 6.0;
				rollingReady = false;
			}

			UpdateRollingSums(length, input, volume);

			double sumW = rollingSumW;
			double sumWX = rollingSumWX;
			double sumWXX = rollingSumWXX;
			double sumWY = rollingSumWY;
			double sumWXY = rollingSumWXY;

			double slope;
			double intercept;

			double denomW = (sumW * sumWXX) - (sumWX * sumWX);
			if (sumW <= 0.0 || Math.Abs(denomW) < 1e-12)
			{
				double sumX = cachedSumX;
				double sumXX = cachedSumXX;
				double sumY = rollingSumY;
				double sumXY = rollingSumXY;
				double denom = (lengthD * sumXX) - (sumX * sumX);
				slope = Math.Abs(denom) < 1e-12 ? 0.0 : ((lengthD * sumXY) - (sumX * sumY)) / denom;
				intercept = (sumY - slope * sumX) / lengthD;
			}
			else
			{
				slope = ((sumW * sumWXY) - (sumWX * sumWY)) / denomW;
				intercept = (sumWY - slope * sumWX) / sumW;
			}

			double regValue = intercept + slope * (length - 1);

			double sseY = rollingSumY;
			double sseXY = rollingSumXY;
			double sseY2 = rollingSumY2;
			double sseX = cachedSumX;
			double sseXX = cachedSumXX;

			double sse = sseY2
				- 2.0 * intercept * sseY
				- 2.0 * slope * sseXY
				+ lengthD * intercept * intercept
				+ 2.0 * intercept * slope * sseX
				+ slope * slope * sseXX;
			if (sse < 0.0) sse = 0.0;
			double stdDev = Math.Sqrt(sse / lengthD);

			lastRegValue = regValue;
			lastStdDev = stdDev;
			lastCalcBar = currentBar;
		}

		private void UpdateRollingSums(int length, ISeries<double> input, ISeries<double> volume)
		{
			if (currentBar < length - 1)
			{
				rollingReady = false;
				return;
			}

			if (rollingLength != length)
			{
				rollingReady = false;
				rollingLength = length;
				lastRollingBar = -1;
			}

			if (rollingReady && currentBar != lastRollingBar && currentBar != lastRollingBar + 1)
				rollingReady = false;

			int lastIndex = length - 1;
			double yNew = input[0];
			double wNew = VolumeWeighted ? volume[0] : 1.0;

			if (!rollingReady || currentBar == length - 1)
			{
				// Full rebuild
				rollingSumY = 0.0;
				rollingSumXY = 0.0;
				rollingSumY2 = 0.0;
				rollingSumW = 0.0;
				rollingSumWX = 0.0;
				rollingSumWXX = 0.0;
				rollingSumWY = 0.0;
				rollingSumWXY = 0.0;

				for (int i = 0; i < length; i++)
				{
					double y = input[lastIndex - i];
					double w = VolumeWeighted ? volume[lastIndex - i] : 1.0;
					double iD = i;

					rollingSumY += y;
					rollingSumY2 += y * y;
					rollingSumXY += iD * y;
					rollingSumW += w;
					rollingSumWX += iD * w;
					rollingSumWXX += iD * iD * w;
					rollingSumWY += w * y;
					rollingSumWXY += iD * w * y;
				}

				rollingReady = true;
				lastRollingBar = currentBar;
				lastCurrentValue = yNew;
				lastCurrentWeight = wNew;
				return;
			}

			if (currentBar > lastRollingBar)
			{
				// New bar: slide window
				double yOld = input[length];
				double wOld = VolumeWeighted ? volume[length] : 1.0;
				double zOld = wOld * yOld;
				double zNew = wNew * yNew;

				double prevSumY = rollingSumY;
				double prevSumW = rollingSumW;
				double prevSumWX = rollingSumWX;
				double prevSumWXX = rollingSumWXX;
				double prevSumWY = rollingSumWY;

				rollingSumY = prevSumY - yOld + yNew;
				rollingSumY2 = rollingSumY2 - yOld * yOld + yNew * yNew;
				rollingSumXY = rollingSumXY - prevSumY + yOld + (length - 1) * yNew;

				rollingSumW = prevSumW - wOld + wNew;
				rollingSumWX = prevSumWX - prevSumW + wOld + (length - 1) * wNew;
				rollingSumWXX = prevSumWXX - 2.0 * prevSumWX + (prevSumW - wOld) + (double)(length - 1) * (length - 1) * wNew;
				rollingSumWY = prevSumWY - zOld + zNew;
				rollingSumWXY = rollingSumWXY - prevSumWY + zOld + (length - 1) * zNew;

				lastRollingBar = currentBar;
				lastCurrentValue = yNew;
				lastCurrentWeight = wNew;
				return;
			}

			// Same bar, tick update
			double deltaY = yNew - lastCurrentValue;
			double deltaW = wNew - lastCurrentWeight;
			if (deltaY == 0.0 && deltaW == 0.0)
				return;

			double zPrev = lastCurrentWeight * lastCurrentValue;
			double zCurr = wNew * yNew;
			double deltaZ = zCurr - zPrev;

			rollingSumY += deltaY;
			rollingSumY2 += yNew * yNew - lastCurrentValue * lastCurrentValue;
			rollingSumXY += (length - 1) * deltaY;
			rollingSumW += deltaW;
			rollingSumWX += (length - 1) * deltaW;
			rollingSumWXX += (double)(length - 1) * (length - 1) * deltaW;
			rollingSumWY += deltaZ;
			rollingSumWXY += (length - 1) * deltaZ;

			lastCurrentValue = yNew;
			lastCurrentWeight = wNew;
		}

		private void EnsureArraySize(int needed)
		{
			if (regValues != null && regArraySize >= needed) return;
			int newSize = Math.Max(needed, regArraySize * 2);
			if (newSize < 4096) newSize = 4096;

			var rNew = new double[newSize];
			var sNew = new double[newSize];
			if (regValues != null)
			{
				Array.Copy(regValues, rNew, regArraySize);
				Array.Copy(stdValues, sNew, regArraySize);
			}
			for (int i = regArraySize; i < newSize; i++)
			{
				rNew[i] = double.NaN;
				sNew[i] = double.NaN;
			}
			regValues = rNew;
			stdValues = sNew;
			regArraySize = newSize;
		}

		private void ResetRollingState()
		{
			cachedLength = -1;
			rollingReady = false;
			rollingLength = -1;
			lastRollingBar = -1;
			lastCalcBar = -1;
			lastRegValue = double.NaN;
			lastStdDev = double.NaN;
		}

		private void RecalculateSeriesForLength(int length, Bars bars, int hostCurrentBar)
		{
			if (bars == null || hostCurrentBar < 0)
				return;

			int maxBar = Math.Min(hostCurrentBar, bars.Count - 1);
			int usableLen = LengthToBars(length, bars, hostCurrentBar);
			EnsureArraySize(maxBar + 1);
			for (int barIdx = 0; barIdx <= maxBar; barIdx++)
			{
				if (usableLen < 2 || barIdx < usableLen - 1)
				{
					regValues[barIdx] = double.NaN;
					stdValues[barIdx] = double.NaN;
					continue;
				}

				ComputeRegressionAtBar(barIdx, usableLen, bars, out double reg, out double std);
				regValues[barIdx] = reg;
				stdValues[barIdx] = std;
			}

			if (maxBar >= 0 && maxBar < regArraySize)
			{
				lastCalcBar = maxBar;
				lastRegValue = regValues[maxBar];
				lastStdDev = stdValues[maxBar];
			}
		}

		private void ComputeRegressionAtBar(int barIndex, int length, Bars bars, out double regValue, out double stdDev)
		{
			double sumY = 0.0;
			double sumXY = 0.0;
			double sumY2 = 0.0;
			double sumW = 0.0;
			double sumWX = 0.0;
			double sumWXX = 0.0;
			double sumWY = 0.0;
			double sumWXY = 0.0;

			int barsCount = bars.Count;
			for (int i = 0; i < length; i++)
			{
				int absIdx = barIndex - (length - 1 - i);
				if (absIdx < 0 || absIdx >= barsCount)
					continue;
				double y = bars.GetClose(absIdx);
				double w = VolumeWeighted ? bars.GetVolume(absIdx) : 1.0;
				double iD = i;

				sumY += y;
				sumY2 += y * y;
				sumXY += iD * y;
				sumW += w;
				sumWX += iD * w;
				sumWXX += iD * iD * w;
				sumWY += w * y;
				sumWXY += iD * w * y;
			}

			double lengthD = length;
			double sumX = lengthD * (lengthD - 1.0) / 2.0;
			double sumXX = (lengthD - 1.0) * lengthD * (2.0 * lengthD - 1.0) / 6.0;

			double slope;
			double intercept;
			double denomW = (sumW * sumWXX) - (sumWX * sumWX);

			if (sumW <= 0.0 || Math.Abs(denomW) < 1e-12)
			{
				double denom = (lengthD * sumXX) - (sumX * sumX);
				slope = Math.Abs(denom) < 1e-12 ? 0.0 : ((lengthD * sumXY) - (sumX * sumY)) / denom;
				intercept = (sumY - slope * sumX) / lengthD;
			}
			else
			{
				slope = ((sumW * sumWXY) - (sumWX * sumWY)) / denomW;
				intercept = (sumWY - slope * sumWX) / sumW;
			}

			regValue = intercept + slope * (length - 1);

			double sse = sumY2
				- 2.0 * intercept * sumY
				- 2.0 * slope * sumXY
				+ lengthD * intercept * intercept
				+ 2.0 * intercept * slope * sumX
				+ slope * slope * sumXX;
			if (sse < 0.0) sse = 0.0;
			stdDev = Math.Sqrt(sse / lengthD);
		}

		private int LengthToBars(int length, Bars bars, int hostCurrentBar)
		{
			switch (LengthMode)
			{
				case LengthUnit.Bars: return BarsLengthAtBar(length, bars, bars != null ? bars.Count - 1 : 0);
				case LengthUnit.Sessions: return SessionsToBars(length, bars);
				default: return CalendarDaysToBars(length, bars);
			}
		}

		private int BarsLengthAtBar(int length, Bars bars, int barIndex)
		{
			if (bars == null || barIndex < 1)
				return 2;

			int maxBar = Math.Min(barIndex, bars.Count - 1);
			return Math.Max(2, Math.Min(length, maxBar + 1));
		}

		private int SessionsToBars(int sessions, Bars bars)
		{
			if (bars == null || bars.Count < 2)
				return Math.Min(2, currentBar + 1);

			return SessionsToBarsAtBar(sessions, bars, bars.Count - 1);
		}

		private int SessionsToBarsAtBar(int sessions, Bars bars, int barIndex)
		{
			if (bars == null || barIndex < 1)
				return 2;

			int maxBar = Math.Min(barIndex, bars.Count - 1);

			if (sessionStartBars.Count < 2)
				return Math.Max(2, maxBar + 1);

			int sampleCount = Math.Min(sessionStartBars.Count - 1, 60);
			int sampleStartIdx = sessionStartBars.Count - 1 - sampleCount;
			double avgBarsPerSession = (double)(sessionStartBars[sessionStartBars.Count - 1] - sessionStartBars[sampleStartIdx]) / sampleCount;

			int estimatedLength = (int)Math.Round(avgBarsPerSession * Math.Max(1, sessions));
			return Math.Max(2, Math.Min(estimatedLength, maxBar + 1));
		}

		private int CalendarDaysToBars(int calendarDays, Bars bars)
		{
			if (bars == null || bars.Count < 2)
				return Math.Min(2, currentBar + 1);

			return CalendarDaysToBarsAtBar(calendarDays, bars, bars.Count - 1);
		}

		private int CalendarDaysToBarsAtBar(int calendarDays, Bars bars, int barIndex)
		{
			if (bars == null || barIndex < 1)
				return 2;

			int maxBar = Math.Min(barIndex, bars.Count - 1);
			DateTime barTime = bars.GetTime(maxBar);
			DateTime cutoff = barTime.AddDays(-calendarDays);

			int lo = 0;
			int hi = maxBar;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (bars.GetTime(mid) < cutoff)
					lo = mid + 1;
				else
					hi = mid;
			}

			int barCount = maxBar - lo + 1;
			return Math.Max(2, barCount);
		}

		#region Public Data Access

		public bool IsRegressionValueReady(int barsAgo)
		{
			int barIdx = currentBar - barsAgo;
			return barIdx >= 0 && barIdx < regArraySize && !double.IsNaN(regValues[barIdx]) && !double.IsNaN(stdValues[barIdx]);
		}

		public double GetRegressionValue(int barsAgo)
		{
			int barIdx = currentBar - barsAgo;
			if (barIdx < 0 || barIdx >= regArraySize) return double.NaN;
			return regValues[barIdx];
		}

		public double GetStdDevValue(int barsAgo)
		{
			int barIdx = currentBar - barsAgo;
			if (barIdx < 0 || barIdx >= regArraySize) return double.NaN;
			return stdValues[barIdx];
		}

		public double GetBandValue(int barsAgo, double sdMultiple)
		{
			int barIdx = currentBar - barsAgo;
			if (barIdx < 0 || barIdx >= regArraySize) return double.NaN;
			double rv = regValues[barIdx];
			double sd = stdValues[barIdx];
			if (double.IsNaN(rv) || double.IsNaN(sd)) return double.NaN;
			return rv + sdMultiple * sd;
		}

		// Absolute-bar-indexed accessors — for a host (like VolWLinRegBandsDetrended) that needs
		// to redraw the whole visible chart range each frame, not just values near CurrentBar.
		public double GetRegressionValueAtBar(int barIndex)
		{
			if (regValues == null || barIndex < 0 || barIndex >= regArraySize) return double.NaN;
			return regValues[barIndex];
		}

		public double GetStdDevValueAtBar(int barIndex)
		{
			if (stdValues == null || barIndex < 0 || barIndex >= regArraySize) return double.NaN;
			return stdValues[barIndex];
		}

		public string GetDiagnosticInfo(Bars bars)
		{
			int barIdx = currentBar;
			int len = LengthToBars(Length, bars, currentBar);
			double rvRaw = (barIdx >= 0 && barIdx < regArraySize) ? regValues[barIdx] : double.NaN;
			return string.Format("LengthMode={0} Length={1} EffectiveLength={2} CurrentBar={3} BarsCount={4} regArraySize={5} regValues[CurrentBar]={6}",
				LengthMode, Length, len, currentBar, bars != null ? bars.Count : -1, regArraySize, rvRaw);
		}

		#endregion
	}
}
