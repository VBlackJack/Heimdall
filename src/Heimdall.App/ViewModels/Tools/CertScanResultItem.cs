/*
 * Copyright 2026 Julien Bombled
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System.ComponentModel;
using System.Windows.Media;
using Heimdall.App.Services;
using Heimdall.App.Views.Tools;
using Heimdall.Core.Localization;
using Heimdall.Core.Security;

namespace Heimdall.App.ViewModels.Tools;

/// <summary>
/// One certificate card of a port scan. Its texts are written again in place on a language
/// change: a new list of cards would close the certificate chains the user has opened.
/// </summary>
internal sealed class CertScanResultItem : INotifyPropertyChanged
{
    private readonly CertInspectionSummary _summary;

    public CertScanResultItem(CertInspectionSummary summary, Brush hostnameMatchBrush, Brush expirationBrush)
    {
        _summary = summary ?? throw new ArgumentNullException(nameof(summary));
        HostnameMatchBrush = hostnameMatchBrush;
        ExpirationBrush = expirationBrush;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Port => _summary.Port;
    public string Subject => _summary.Subject;
    public string Issuer => _summary.Issuer;
    public string ValidFrom => _summary.NotBefore.ToString("yyyy-MM-dd HH:mm:ss UTC");
    public string Serial => _summary.Serial;
    public string Thumbprint => _summary.Thumbprint;
    public string SigAlgorithm => _summary.SigAlgorithm;
    public IReadOnlyList<string> Sans => _summary.Sans;
    public string TlsVersion => _summary.TlsVersion;
    public IReadOnlyList<CertChainElement> Chain => _summary.Chain;
    public Brush HostnameMatchBrush { get; }
    public Brush ExpirationBrush { get; }

    public string PortLabel { get; private set; } = string.Empty;
    public string ValidTo { get; private set; } = string.Empty;
    public string KeySizeText { get; private set; } = string.Empty;
    public string HostnameMatchText { get; private set; } = string.Empty;
    public string ExpirationText { get; private set; } = string.Empty;
    public string ChainHeader { get; private set; } = string.Empty;
    public string SubjectLabel { get; private set; } = string.Empty;
    public string IssuerLabel { get; private set; } = string.Empty;
    public string ValidFromLabel { get; private set; } = string.Empty;
    public string ValidToLabel { get; private set; } = string.Empty;
    public string SerialLabel { get; private set; } = string.Empty;
    public string ThumbprintLabel { get; private set; } = string.Empty;
    public string SigAlgorithmLabel { get; private set; } = string.Empty;
    public string KeySizeLabel { get; private set; } = string.Empty;
    public string TlsVersionLabel { get; private set; } = string.Empty;
    public string SansLabel { get; private set; } = string.Empty;

    /// <summary>Writes every translated text of the card in the current language.</summary>
    public void Localize(LocalizationManager? localizer)
    {
        string L(string key) => localizer?[key] ?? key;

        PortLabel = string.Format(L("ToolCertScanPortHeader"), Port, NetworkToolPresets.GetTlsServiceLabel(Port));
        ValidTo = CertInspectorView.DescribeValidTo(localizer, _summary);
        KeySizeText = CertInspectorView.DescribeKeySize(localizer, _summary);
        HostnameMatchText = CertInspectorView.DescribeHostnameMatch(localizer, _summary);
        ExpirationText = CertInspectorView.DescribeExpiration(localizer, _summary);
        ChainHeader = $"{L("ToolCertChainTitle")} ({Chain.Count})";
        SubjectLabel = L("ToolCertSubject");
        IssuerLabel = L("ToolCertIssuer");
        ValidFromLabel = L("ToolCertValidFrom");
        ValidToLabel = L("ToolCertValidTo");
        SerialLabel = L("ToolCertSerial");
        ThumbprintLabel = L("ToolCertThumbprint");
        SigAlgorithmLabel = L("ToolCertSigAlg");
        KeySizeLabel = L("ToolCertKeySize");
        TlsVersionLabel = L("ToolCertTlsVersion");
        SansLabel = L("ToolCertSans");

        // An empty name tells the bindings that every property may have changed.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
