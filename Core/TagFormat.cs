using System;
using System.Collections.Generic;
using System.Globalization;

namespace AE2DeepSpace.Core
{
    /// <summary>
    /// Shared tag rendering for tooltips and the placeholder window. The value formatting was moved
    /// here from the duplicated FormatTagValue helpers in ModEntry.cs and Items/ItemFactory.cs so the
    /// two call sites cannot drift .
    /// </summary>
    public static class TagFormat
    {
        // Named format shared by float and double renders .
        private const string NumberFormat = "0.###";

        // What a payload tag renders as instead of its value. + stores multi-KB JSON in these
        // tags, and the tooltip must never paste that on every hover .
        public const string PayloadPlaceholder = "<data>";

        private const int DefaultMaxLines = 8;

        /// <summary>
        /// Renders one tag value. TagState has no type discriminator: valueEnabled, valueInt,
        /// valueFloat, valueLong, valueDouble and valueBool all coexist on the same object
        /// so the following rule is the contract:
        /// non-empty string, then the first non-zero numeric in long/int/double/float order, then
        /// bool, then the enabled marker. When every numeric is zero the result is "0", unless the
        /// tag is enabled and carries nothing else -- the marker-only case (role tags such as
        /// AE2_PART_TAG) renders "1". This keeps a genuine int 0 from rendering as "1".
        /// </summary>
        public static string Value(TagState tag)
        {
            if (tag == null)
            {
                return string.Empty;
            }

            string text = tag.GetString();
            if (!string.IsNullOrEmpty(text))
            {
                return text;
            }

            long longValue = tag.GetLong();
            if (longValue != 0L)
            {
                return longValue.ToString(CultureInfo.InvariantCulture);
            }

            int intValue = tag.GetInt();
            if (intValue != 0)
            {
                return intValue.ToString(CultureInfo.InvariantCulture);
            }

            double doubleValue = tag.GetDouble();
            if (doubleValue != 0d)
            {
                return doubleValue.ToString(NumberFormat, CultureInfo.InvariantCulture);
            }

            float floatValue = tag.GetFloat();
            if (floatValue != 0f)
            {
                return floatValue.ToString(NumberFormat, CultureInfo.InvariantCulture);
            }

            if (tag.GetBool())
            {
                return "true";
            }

            // Marker-only tag (enabled with every value field at its default) renders "1"; everything
            // else -- including an explicit numeric zero -- renders "0".
            return tag.IsEnabled() ? "1" : "0";
        }

        /// <summary>
        /// Builds the "key = value" block used by both the tooltip and the placeholder window.
        /// Payload tags render as "key = &lt;data&gt;". At most <paramref name="maxLines"/> value
        /// lines are emitted; any remainder collapses into a trailing "... (+N more)" line.
        /// </summary>
        public static string Summary(GameItem item, int maxLines = DefaultMaxLines)
        {
            TagSystem state = item?.modifiedState;
            if (state == null)
            {
                return string.Empty;
            }

            if (maxLines < 1)
            {
                maxLines = 1;
            }

            List<string> lines = new List<string>();
            int total = 0;
            foreach (KeyValuePair<string, TagState> entry in state.dict)
            {
                if (!Ae2.IsAe2Tag(entry.Key))
                {
                    continue;
                }

                total++;
                if (lines.Count < maxLines)
                {
                    string value = IsPayloadTag(entry.Key) ? PayloadPlaceholder : Value(entry.Value);
                    lines.Add(entry.Key + " = " + value);
                }
            }

            int omitted = total - lines.Count;
            if (omitted > 0)
            {
                lines.Add("… (+" + omitted.ToString(CultureInfo.InvariantCulture) + " more)");
            }

            return string.Join("\n", lines);
        }

        /// <summary>
        /// True for tags that hold bulk payloads . Summary and the tooltip print the
        /// placeholder instead of the value for these.
        /// </summary>
        public static bool IsPayloadTag(string key)
        {
            switch (key)
            {
                case Ae2.AE2_CELL_DATA:
                case Ae2.AE2_CELL_REF:
                case Ae2.AE2_PATTERN_DATA:
                case Ae2.AE2_BUS_CONFIG:
                case Ae2.AE2_PROVIDER_STATE:
                case Ae2.AE2_CPU_JOBS:
                case Ae2.AE2_CPU_STATE:
                    return true;
                default:
                    return false;
            }
        }
    }
}
