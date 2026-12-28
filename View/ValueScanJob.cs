using ClashManager.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using ComboBox = System.Windows.Controls.ComboBox;


namespace ClashManager.View
{
    // One value scan with what it takes to fill its boxes: parked and resumed as a whole.
    internal sealed class ValueScanJob : IDisposable
    {
        public ValueScanJob(string key, NavisSearchHelper.ValueScanSession session)
        {
            Key = key;
            Session = session;
        }

        public string Key { get; }
        public NavisSearchHelper.ValueScanSession Session { get; }
        public HashSet<ComboBox> Waiters { get; } = new HashSet<ComboBox>();
        // The values already published to the boxes, null before the first publication.
        public List<string> Partial { get; set; }
        public Stopwatch SincePublished { get; } = new Stopwatch();

        public void Dispose()
        {
            Session.Dispose();
        }
    }
}
