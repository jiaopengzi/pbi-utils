// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\TimeIntelligence\ScaffoldPeriodDefinitions.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 保存本地51项参考期间的声明式定义, 不执行参考CSX或删除已有对象.

namespace PbiUtils.Application.Calendar.TimeIntelligence;

/// <summary>每个期间的完整 DAX 独立绑定所选基础度量和日期角色.</summary>
internal static class ScaffoldPeriodDefinitions
{
    /// <summary>原始序号和模板标识用于生成稳定的度量值名称.</summary>
    internal sealed record Definition(int Ordinal, ScaffoldPeriodTemplate Template, string Expression);

    // DATESBETWEEN 的两个空端点会覆盖整张日历. 本期累计和比较项都要先确认存在截止日,
    // 不能要求起点也存在, 否则会丢失日历首周的有效日期.
    internal static readonly Definition[] All =
    [
        new(0, new("AC", "Day", "AC", "AC：当前选择日期对应的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR Result =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            RETURN
                Result
            """),
        new(1, new("PD", "Day", "PD", "PD：当前选择日期的前一日的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, DAY )
            VAR Result =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            RETURN
                Result
            """),
        new(2, new("ΔPD", "Day", "ΔPD", "ΔPD = AC-PD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, DAY )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PreviousDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result = SelectedDayValue - PreviousDayValue
            RETURN
                Result
            """),
        new(3, new("DOD.%", "Day", "DOD.%", "DOD.% = ( AC - PD ) / PD * 100%，即日环比。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, DAY )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PreviousDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result =
                DIVIDE ( SelectedDayValue - PreviousDayValue, PreviousDayValue, BLANK () )
            RETURN
                Result
            """),
        new(4, new("PY", "Day", "PY", "PY：当前选择日期的前一年相同日期的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR Result =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            RETURN
                Result
            """),
        new(5, new("ΔPY", "Day", "ΔPY", "ΔPY = AC - PY。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorYearDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result = SelectedDayValue - PriorYearDayValue
            RETURN
                Result
            """),
        new(6, new("YOY.%", "Day", "YOY.%", "YOY.% = ( AC - PY ) / PY * 100%，即同比去年。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorYearDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result =
                DIVIDE ( SelectedDayValue - PriorYearDayValue, PriorYearDayValue, BLANK () )
            RETURN
                Result
            """),
        new(7, new("PW", "Week", "PW", "PW：当前所选日期对应周几的上一周周几，例如：当前选择是周一，PW 表示上周一。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -7, DAY )
            VAR Result =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            RETURN
                Result
            """),
        new(8, new("ΔPW", "Week", "ΔPW", "ΔPW = AC-PW。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -7, DAY )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorWeekDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result = SelectedDayValue - PriorWeekDayValue
            RETURN
                Result
            """),
        new(9, new("WOW.%", "Week", "WOW.%", "WOW.% = ( AC - PW ) / PW * 100%，即周环比。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -7, DAY )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorWeekDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result =
                DIVIDE ( SelectedDayValue - PriorWeekDayValue, PriorWeekDayValue, BLANK () )
            RETURN
                Result
            """),
        new(10, new("WTD", "Week", "WTD", "WTD：当前所选日期对应周累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR DaysSinceMonday =
                WEEKDAY ( SelectedEndDate, 3 )
            // 从所选日期回退到本周一, 周一偏移为 0, 周日为 6.
            VAR CurrentPeriodStartDate =
                DATEADD ( SelectedEndDate, - DaysSinceMonday, DAY )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR Result =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            RETURN
                Result
            """),
        new(11, new("PWTD", "Week", "PWTD", "PWTD：当前所选日期对应上周累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR DaysSinceMonday =
                WEEKDAY ( SelectedEndDate, 3 )
            // 从所选日期回退到本周一, 周一偏移为 0, 周日为 6.
            VAR CurrentPeriodStartDate =
                DATEADD ( SelectedEndDate, - DaysSinceMonday, DAY )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -7, DAY )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -7, DAY )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(12, new("ΔPWTD", "Week", "ΔPWTD", "ΔPWTD = WTD - PWTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR DaysSinceMonday =
                WEEKDAY ( SelectedEndDate, 3 )
            // 从所选日期回退到本周一, 周一偏移为 0, 周日为 6.
            VAR CurrentPeriodStartDate =
                DATEADD ( SelectedEndDate, - DaysSinceMonday, DAY )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -7, DAY )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -7, DAY )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR WeekToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousWeekToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = WeekToDateValue - PreviousWeekToDateValue
            RETURN
                Result
            """),
        new(13, new("ΔPWTD.%", "Week", "ΔPWTD.%", "ΔPWTD.% = ( WTD - PWTD ) / PWTD * 100%，即周累计环比。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR DaysSinceMonday =
                WEEKDAY ( SelectedEndDate, 3 )
            // 从所选日期回退到本周一, 周一偏移为 0, 周日为 6.
            VAR CurrentPeriodStartDate =
                DATEADD ( SelectedEndDate, - DaysSinceMonday, DAY )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -7, DAY )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -7, DAY )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR WeekToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousWeekToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    WeekToDateValue - PreviousWeekToDateValue,
                    PreviousWeekToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(14, new("PYWTD", "Week", "PYWTD", "PYWTD：当前所选日期对应去年相同周的累计的值。 保留参考的去年公历同周整周口径（周一开始，非ISO周），不按当前星期截断。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR DaysSinceMonday =
                WEEKDAY ( SelectedEndDate, 3 )
            // 从所选日期回退到本周一, 周一偏移为 0, 周日为 6.
            VAR CurrentPeriodStartDate =
                DATEADD ( SelectedEndDate, - DaysSinceMonday, DAY )
            VAR SelectedWeekNumber =
                WEEKNUM ( SelectedEndDate, 2 )
            VAR SelectedYear =
                YEAR ( SelectedEndDate )
            // 按周一起算的公历周号匹配去年整周, 保留日期整表筛选.
            VAR ComparisonDates =
                CALCULATETABLE (
                    {{TABLE}},
                    FILTER (
                        ALL ( {{TABLE}} ),
                        WEEKNUM ( {{DATE}}, 2 ) = SelectedWeekNumber
                            && YEAR ( {{DATE}} ) = SelectedYear - 1
                    )
                )
            VAR ComparisonStartDate =
                CALCULATE ( FIRSTDATE ( {{DATE}} ), ComparisonDates )
            VAR ComparisonEndDate =
                CALCULATE ( LASTDATE ( {{DATE}} ), ComparisonDates )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(15, new("ΔPYWTD", "Week", "ΔPYWTD", "ΔPYWTD = WTD - PYWTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR DaysSinceMonday =
                WEEKDAY ( SelectedEndDate, 3 )
            // 从所选日期回退到本周一, 周一偏移为 0, 周日为 6.
            VAR CurrentPeriodStartDate =
                DATEADD ( SelectedEndDate, - DaysSinceMonday, DAY )
            VAR SelectedWeekNumber =
                WEEKNUM ( SelectedEndDate, 2 )
            VAR SelectedYear =
                YEAR ( SelectedEndDate )
            // 按周一起算的公历周号匹配去年整周, 保留日期整表筛选.
            VAR ComparisonDates =
                CALCULATETABLE (
                    {{TABLE}},
                    FILTER (
                        ALL ( {{TABLE}} ),
                        WEEKNUM ( {{DATE}}, 2 ) = SelectedWeekNumber
                            && YEAR ( {{DATE}} ) = SelectedYear - 1
                    )
                )
            VAR ComparisonStartDate =
                CALCULATE ( FIRSTDATE ( {{DATE}} ), ComparisonDates )
            VAR ComparisonEndDate =
                CALCULATE ( LASTDATE ( {{DATE}} ), ComparisonDates )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR WeekToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PriorYearFullWeekValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = WeekToDateValue - PriorYearFullWeekValue
            RETURN
                Result
            """),
        new(16, new("ΔPYWTD.%", "Week", "ΔPYWTD.%", "ΔPYWTD.% = ( WTD - PYWTD ) / PYWTD * 100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR DaysSinceMonday =
                WEEKDAY ( SelectedEndDate, 3 )
            // 从所选日期回退到本周一, 周一偏移为 0, 周日为 6.
            VAR CurrentPeriodStartDate =
                DATEADD ( SelectedEndDate, - DaysSinceMonday, DAY )
            VAR SelectedWeekNumber =
                WEEKNUM ( SelectedEndDate, 2 )
            VAR SelectedYear =
                YEAR ( SelectedEndDate )
            // 按周一起算的公历周号匹配去年整周, 保留日期整表筛选.
            VAR ComparisonDates =
                CALCULATETABLE (
                    {{TABLE}},
                    FILTER (
                        ALL ( {{TABLE}} ),
                        WEEKNUM ( {{DATE}}, 2 ) = SelectedWeekNumber
                            && YEAR ( {{DATE}} ) = SelectedYear - 1
                    )
                )
            VAR ComparisonStartDate =
                CALCULATE ( FIRSTDATE ( {{DATE}} ), ComparisonDates )
            VAR ComparisonEndDate =
                CALCULATE ( LASTDATE ( {{DATE}} ), ComparisonDates )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR WeekToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PriorYearFullWeekValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    WeekToDateValue - PriorYearFullWeekValue,
                    PriorYearFullWeekValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(17, new("PM", "Month", "PM", "PM：当前选择日期对应前一月相同日期的值，若当前选择3月30日，PM 对应的是 2 月 28 日或 2 月 29 日。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, MONTH )
            VAR Result =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            RETURN
                Result
            """),
        new(18, new("ΔPM", "Month", "ΔPM", "ΔPM = AC - PM。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, MONTH )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorMonthDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result = SelectedDayValue - PriorMonthDayValue
            RETURN
                Result
            """),
        new(19, new("MOM.%", "Month", "MOM.%", "MOM.% = ( AC - PM ) / PM * 100%，即环比上月。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, MONTH )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorMonthDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result =
                DIVIDE ( SelectedDayValue - PriorMonthDayValue, PriorMonthDayValue, BLANK () )
            RETURN
                Result
            """),
        new(20, new("MTD", "Month", "MTD", "MTD：当前所选日期对应月累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFMONTH ( SelectedEndDate )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR Result =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            RETURN
                Result
            """),
        new(21, new("PMTD", "Month", "PMTD", "PMTD：当前所选日期对应上月累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFMONTH ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, MONTH )
            // 当前日期落在月末时, 比较期也取月末.
            VAR ComparisonEndDate =
                IF (
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate ),
                    ENDOFMONTH ( ComparisonStartDate ),
                    DATEADD ( SelectedEndDate, -1, MONTH )
                )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(22, new("ΔPMTD", "Month", "ΔPMTD", "ΔPMTD = MTD - PMTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFMONTH ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, MONTH )
            // 当前日期落在月末时, 比较期也取月末.
            VAR ComparisonEndDate =
                IF (
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate ),
                    ENDOFMONTH ( ComparisonStartDate ),
                    DATEADD ( SelectedEndDate, -1, MONTH )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR MonthToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousMonthToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = MonthToDateValue - PreviousMonthToDateValue
            RETURN
                Result
            """),
        new(23, new("ΔPMTD.%", "Month", "ΔPMTD.%", "ΔPMTD.% = ( MTD - PMTD ) / PMTD * 100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFMONTH ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, MONTH )
            // 当前日期落在月末时, 比较期也取月末.
            VAR ComparisonEndDate =
                IF (
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate ),
                    ENDOFMONTH ( ComparisonStartDate ),
                    DATEADD ( SelectedEndDate, -1, MONTH )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR MonthToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousMonthToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    MonthToDateValue - PreviousMonthToDateValue,
                    PreviousMonthToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(24, new("PYMTD", "Month", "PYMTD", "PYMTD：当前所选日期对应去年相同月的累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFMONTH ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            // 当前日期落在月末时, 比较期也取月末.
            VAR ComparisonEndDate =
                IF (
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate ),
                    ENDOFMONTH ( ComparisonStartDate ),
                    DATEADD ( SelectedEndDate, -1, YEAR )
                )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(25, new("ΔPYMTD", "Month", "ΔPYMTD", "ΔPYMTD = MTD - PYMTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFMONTH ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            // 当前日期落在月末时, 比较期也取月末.
            VAR ComparisonEndDate =
                IF (
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate ),
                    ENDOFMONTH ( ComparisonStartDate ),
                    DATEADD ( SelectedEndDate, -1, YEAR )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR MonthToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearMonthToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = MonthToDateValue - PreviousYearMonthToDateValue
            RETURN
                Result
            """),
        new(26, new("ΔPYMTD.%", "Month", "ΔPYMTD.%", "ΔPYMTD.% = ( MTD - PYMTD ) / PYMTD * 100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFMONTH ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            // 当前日期落在月末时, 比较期也取月末.
            VAR ComparisonEndDate =
                IF (
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate ),
                    ENDOFMONTH ( ComparisonStartDate ),
                    DATEADD ( SelectedEndDate, -1, YEAR )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR MonthToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearMonthToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    MonthToDateValue - PreviousYearMonthToDateValue,
                    PreviousYearMonthToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(27, new("PQ", "Quarter", "PQ", "PQ：当前选择日期对应前一季度相同天数的值，若当前选择 5 月 30 日，PQ 对应的是 2 月 28 日或 2 月 29 日。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, QUARTER )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, QUARTER )
            VAR Result =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            RETURN
                Result
            """),
        new(28, new("ΔPQ", "Quarter", "ΔPQ", "ΔPQ = AC - PQ。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, QUARTER )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorQuarterDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result = SelectedDayValue - PriorQuarterDayValue
            RETURN
                Result
            """),
        new(29, new("QOQ.%", "Quarter", "QOQ.%", "QOQ.% = ( AC - PQ ) / PQ * 100%，即环比上季度。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, QUARTER )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorQuarterDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result =
                DIVIDE (
                    SelectedDayValue - PriorQuarterDayValue,
                    PriorQuarterDayValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(30, new("QTD", "Quarter", "QTD", "QTD：当前所选日期对应季度累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR Result =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            RETURN
                Result
            """),
        new(31, new("PQTD", "Quarter", "PQTD", "PQTD：当前所选日期对应上季度累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, QUARTER )
            // 所选日为季末时对齐比较季度末, 季中月末对齐相应月末.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    SelectedEndDate = ENDOFQUARTER ( SelectedEndDate ), ENDOFQUARTER ( ComparisonStartDate ),
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate )
                        && SelectedEndDate < ENDOFQUARTER ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -1, QUARTER ) ),
                    DATEADD ( SelectedEndDate, -1, QUARTER )
                )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(32, new("ΔPQTD", "Quarter", "ΔPQTD", "ΔPQTD = QTD - PQTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, QUARTER )
            // 所选日为季末时对齐比较季度末, 季中月末对齐相应月末.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    SelectedEndDate = ENDOFQUARTER ( SelectedEndDate ), ENDOFQUARTER ( ComparisonStartDate ),
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate )
                        && SelectedEndDate < ENDOFQUARTER ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -1, QUARTER ) ),
                    DATEADD ( SelectedEndDate, -1, QUARTER )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR QuarterToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousQuarterToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = QuarterToDateValue - PreviousQuarterToDateValue
            RETURN
                Result
            """),
        new(33, new("ΔPQTD.%", "Quarter", "ΔPQTD.%", "ΔPQTD.% = ( QTD - PQTD ) / PQTD * 100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, QUARTER )
            // 所选日为季末时对齐比较季度末, 季中月末对齐相应月末.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    SelectedEndDate = ENDOFQUARTER ( SelectedEndDate ), ENDOFQUARTER ( ComparisonStartDate ),
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate )
                        && SelectedEndDate < ENDOFQUARTER ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -1, QUARTER ) ),
                    DATEADD ( SelectedEndDate, -1, QUARTER )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR QuarterToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousQuarterToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    QuarterToDateValue - PreviousQuarterToDateValue,
                    PreviousQuarterToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(34, new("PYQTD", "Quarter", "PYQTD", "PYQTD：当前所选日期对应去年相同季度的累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            // 所选日为季末时对齐比较季度末, 季中月末对齐相应月末.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    SelectedEndDate = ENDOFQUARTER ( SelectedEndDate ), ENDOFQUARTER ( ComparisonStartDate ),
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate )
                        && SelectedEndDate < ENDOFQUARTER ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -1, YEAR ) ),
                    DATEADD ( SelectedEndDate, -1, YEAR )
                )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(35, new("ΔPYQTD", "Quarter", "ΔPYQTD", "ΔPYQTD = QTD - PYQTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            // 所选日为季末时对齐比较季度末, 季中月末对齐相应月末.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    SelectedEndDate = ENDOFQUARTER ( SelectedEndDate ), ENDOFQUARTER ( ComparisonStartDate ),
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate )
                        && SelectedEndDate < ENDOFQUARTER ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -1, YEAR ) ),
                    DATEADD ( SelectedEndDate, -1, YEAR )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR QuarterToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearQuarterToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = QuarterToDateValue - PreviousYearQuarterToDateValue
            RETURN
                Result
            """),
        new(36, new("ΔPYQTD.%", "Quarter", "ΔPYQTD.%", "ΔPYQTD.% = ( QTD - PYQTD ) / PYQTD * 100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFQUARTER ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            // 所选日为季末时对齐比较季度末, 季中月末对齐相应月末.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    SelectedEndDate = ENDOFQUARTER ( SelectedEndDate ), ENDOFQUARTER ( ComparisonStartDate ),
                    SelectedEndDate = ENDOFMONTH ( SelectedEndDate )
                        && SelectedEndDate < ENDOFQUARTER ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -1, YEAR ) ),
                    DATEADD ( SelectedEndDate, -1, YEAR )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR QuarterToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearQuarterToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    QuarterToDateValue - PreviousYearQuarterToDateValue,
                    PreviousYearQuarterToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(37, new("PH", "HalfYear", "PH", "PH：当前选择日期对应前一半年度相同天数的值，若当前选择 11 月 30 日，PH 对应的是 5 月 30 日。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -6, MONTH )
            VAR Result =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            RETURN
                Result
            """),
        new(38, new("ΔPH", "HalfYear", "ΔPH", "ΔPH = AC - PH。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -6, MONTH )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorHalfYearDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result = SelectedDayValue - PriorHalfYearDayValue
            RETURN
                Result
            """),
        new(39, new("HOH.%", "HalfYear", "HOH.%", "HOH.% = ( AC - PH ) / PH * 100%，即环比前一个半年度。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -6, MONTH )
            VAR SelectedDayValue =
                CALCULATE ( {{MEASURE}}, SelectedEndDate )
            VAR PriorHalfYearDayValue =
                CALCULATE ( {{MEASURE}}, ComparisonEndDate )
            VAR Result =
                DIVIDE (
                    SelectedDayValue - PriorHalfYearDayValue,
                    PriorHalfYearDayValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(40, new("HTD", "HalfYear", "HTD", "HTD：当前所选日期对应半年度累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentYearStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    CurrentYearStartDate,
                    DATEADD ( CurrentYearStartDate, 6, MONTH )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR Result =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            RETURN
                Result
            """),
        new(41, new("PHTD", "HalfYear", "PHTD", "PHTD：当前所选日期对应前一个半年度累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentYearStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    CurrentYearStartDate,
                    DATEADD ( CurrentYearStartDate, 6, MONTH )
                )
            VAR ComparisonStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    DATEADD ( CurrentYearStartDate, -6, MONTH ),
                    CurrentYearStartDate
                )
            // 6 月末和 12 月末对齐到上一半年的末日, 其余日期向前移动六个月.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    MOD ( MONTH ( SelectedEndDate ), 6 ) = 0
                        && SelectedEndDate = ENDOFMONTH ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -6, MONTH ) ),
                    DATEADD ( SelectedEndDate, -6, MONTH )
                )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(42, new("ΔPHTD", "HalfYear", "ΔPHTD", "ΔPHTD = HTD - PHTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentYearStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    CurrentYearStartDate,
                    DATEADD ( CurrentYearStartDate, 6, MONTH )
                )
            VAR ComparisonStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    DATEADD ( CurrentYearStartDate, -6, MONTH ),
                    CurrentYearStartDate
                )
            // 6 月末和 12 月末对齐到上一半年的末日, 其余日期向前移动六个月.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    MOD ( MONTH ( SelectedEndDate ), 6 ) = 0
                        && SelectedEndDate = ENDOFMONTH ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -6, MONTH ) ),
                    DATEADD ( SelectedEndDate, -6, MONTH )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR HalfYearToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousHalfYearToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = HalfYearToDateValue - PreviousHalfYearToDateValue
            RETURN
                Result
            """),
        new(43, new("ΔPHTD.%", "HalfYear", "ΔPHTD.%", "ΔPHTD.% = ( HTD - PHTD ) / PHTD * 100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentYearStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    CurrentYearStartDate,
                    DATEADD ( CurrentYearStartDate, 6, MONTH )
                )
            VAR ComparisonStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    DATEADD ( CurrentYearStartDate, -6, MONTH ),
                    CurrentYearStartDate
                )
            // 6 月末和 12 月末对齐到上一半年的末日, 其余日期向前移动六个月.
            VAR ComparisonEndDate =
                SWITCH (
                    TRUE (),
                    MOD ( MONTH ( SelectedEndDate ), 6 ) = 0
                        && SelectedEndDate = ENDOFMONTH ( SelectedEndDate ), ENDOFMONTH ( DATEADD ( SelectedEndDate, -6, MONTH ) ),
                    DATEADD ( SelectedEndDate, -6, MONTH )
                )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR HalfYearToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousHalfYearToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    HalfYearToDateValue - PreviousHalfYearToDateValue,
                    PreviousHalfYearToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(44, new("PYHTD", "HalfYear", "PYHTD", "PYHTD：当前所选日期对应去年相同半年度的累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentYearStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    CurrentYearStartDate,
                    DATEADD ( CurrentYearStartDate, 6, MONTH )
                )
            VAR ComparisonStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    DATEADD ( CurrentYearStartDate, -1, YEAR ),
                    DATEADD ( CurrentYearStartDate, -6, MONTH )
                )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(45, new("ΔPYHTD", "HalfYear", "ΔPYHTD", "ΔPYHTD = HTD - PYHTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentYearStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    CurrentYearStartDate,
                    DATEADD ( CurrentYearStartDate, 6, MONTH )
                )
            VAR ComparisonStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    DATEADD ( CurrentYearStartDate, -1, YEAR ),
                    DATEADD ( CurrentYearStartDate, -6, MONTH )
                )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR HalfYearToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearHalfYearToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = HalfYearToDateValue - PreviousYearHalfYearToDateValue
            RETURN
                Result
            """),
        new(46, new("ΔPYHTD.%", "HalfYear", "ΔPYHTD.%", "ΔPYHTD.% = ( HTD - PYHTD ) / PYHTD * 100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentYearStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    CurrentYearStartDate,
                    DATEADD ( CurrentYearStartDate, 6, MONTH )
                )
            VAR ComparisonStartDate =
                IF (
                    MONTH ( SelectedEndDate ) < 7,
                    DATEADD ( CurrentYearStartDate, -1, YEAR ),
                    DATEADD ( CurrentYearStartDate, -6, MONTH )
                )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR HalfYearToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearHalfYearToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    HalfYearToDateValue - PreviousYearHalfYearToDateValue,
                    PreviousYearHalfYearToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
        new(47, new("YTD", "Year", "YTD", "YTD：当前所选日期对应年累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR Result =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            RETURN
                Result
            """),
        new(48, new("PYTD", "Year", "PYTD", "PYTD：当前所选日期对应上一年累计的值。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR Result =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            RETURN
                Result
            """),
        new(49, new("ΔPYTD", "Year", "ΔPYTD", "ΔPYTD = YTD - PYTD。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR YearToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result = YearToDateValue - PreviousYearToDateValue
            RETURN
                Result
            """),
        new(50, new("ΔPYTD.%", "Year", "ΔPYTD.%", "ΔPYTD.%=(YTD-PYTD)/PYTD*100%。"),
            """
            VAR SelectedEndDate =
                LASTDATE ( {{DATE}} )
            VAR CurrentPeriodStartDate =
                STARTOFYEAR ( SelectedEndDate )
            VAR ComparisonStartDate =
                DATEADD ( CurrentPeriodStartDate, -1, YEAR )
            VAR ComparisonEndDate =
                DATEADD ( SelectedEndDate, -1, YEAR )
            VAR CurrentPeriodDates =
                DATESBETWEEN ( {{DATE}}, CurrentPeriodStartDate, SelectedEndDate )
            VAR ComparisonDates =
                DATESBETWEEN ( {{DATE}}, ComparisonStartDate, ComparisonEndDate )
            VAR YearToDateValue =
                IF ( NOT ISBLANK ( SelectedEndDate ), CALCULATE ( {{MEASURE}}, CurrentPeriodDates ) )
            VAR PreviousYearToDateValue =
                IF (
                    ComparisonStartDate = BLANK () || ComparisonEndDate = BLANK (),
                    BLANK (),
                    CALCULATE ( {{MEASURE}}, ComparisonDates )
                )
            VAR Result =
                DIVIDE (
                    YearToDateValue - PreviousYearToDateValue,
                    PreviousYearToDateValue,
                    BLANK ()
                )
            RETURN
                Result
            """),
    ];
}
