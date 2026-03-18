using System.Linq;
using System.Net;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Stegosaur.Core.Analysis;
using Stegosaur.Core.Diagnostics;
using Stegosaur.Core.Metrics;
using Stegosaur.Core.Probes;

namespace Stegosaur.Desktop;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly SessionController _controller;
    private readonly DispatcherTimer _updateTimer;
    private readonly Dictionary<IPAddress, TargetStatsCard> _targetCards = new();
    private ProbeStatsCard? _dnsCard;
    private ProbeStatsCard? _httpCard;
    private Border? _mtrCard;
    private int _maxPings = 10;
    private CancellationTokenSource? _autoStopCts;
    private bool _isStopping;
    private bool _isClosing;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();

        // Create a collection for SessionController (not used for display)
        var samples = new System.Collections.ObjectModel.ObservableCollection<Stegosaur.Core.Probes.PingProbeSample>();
        _controller = new SessionController(samples);

        _updateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        _updateTimer.Tick += (_, _) => UpdateLiveStats();
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _autoStopCts?.Cancel();
            _autoStopCts?.Dispose();
            _autoStopCts = null;
            _isStopping = false;

            // Clear previous results
            ResultsPanel.Children.Clear();
            _targetCards.Clear();
            _dnsCard = null;
            _httpCard = null;
            _mtrCard = null;

            var dnsEnabled = DnsEnabledCheckBox.IsChecked == true;
            var dnsHost = (DnsHostTextBox.Text ?? string.Empty).Trim();
            if (dnsEnabled && string.IsNullOrWhiteSpace(dnsHost))
            {
                throw new InvalidOperationException("DNS host is required when DNS probe is enabled.");
            }

            var httpEnabled = HttpEnabledCheckBox.IsChecked == true;
            var httpUrl = (HttpUrlTextBox.Text ?? string.Empty).Trim();
            if (httpEnabled && string.IsNullOrWhiteSpace(httpUrl))
            {
                throw new InvalidOperationException("HTTP URL is required when HTTP probe is enabled.");
            }

            // Parse custom target from IP mask (only if enabled)
            var customTargets = new List<IPAddress>();
            string? mtrTarget = null;
            if (CustomTargetCheckBox.IsChecked == true)
            {
                var customIp = GetCustomIpAddress();
                if (customIp != null)
                {
                    customTargets.Add(customIp);
                    mtrTarget = customIp.ToString();
                }
            }

            _maxPings = 10;

            await _controller.StartAsync(
                includeGateway: GatewayCheckBox.IsChecked == true,
                customTargets: customTargets,
                mtrTarget: mtrTarget,
                interval: TimeSpan.FromSeconds(1),
                timeout: TimeSpan.FromSeconds(1),
                dnsEnabled: dnsEnabled,
                dnsHost: dnsHost,
                tcpEnabled: false,
                tcpHost: "",
                tcpPort: 443,
                httpEnabled: httpEnabled,
                httpUrl: httpUrl,
                maxPings: _maxPings);

            // Create stat cards for each ping target
            var targets = _controller.PingTargets;
            if (targets != null)
            {
                foreach (var target in targets)
                {
                    var card = new TargetStatsCard(target, _maxPings);
                    _targetCards[target] = card;
                    ResultsPanel.Children.Add(card.GetControl());
                }
            }

            // Create DNS card if enabled
            if (dnsEnabled)
            {
                _dnsCard = new ProbeStatsCard("System DNS Lookup", $"System resolver lookup for {dnsHost}");
                ResultsPanel.Children.Add(_dnsCard.GetControl());
            }

            // Create HTTP card if enabled
            if (httpEnabled)
            {
                _httpCard = new ProbeStatsCard("HTTP Headers", $"Fresh request to headers: {httpUrl}");
                ResultsPanel.Children.Add(_httpCard.GetControl());
            }

            // Create MTR card placeholder if MTR is running
            if (!string.IsNullOrWhiteSpace(mtrTarget))
            {
                _mtrCard = CreateMtrTable(new List<Stegosaur.Core.Probes.MtrHopStatus>());
                ResultsPanel.Children.Add(_mtrCard);
            }

            StartButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            StatusTextBlock.Text = $"Test running... ({_maxPings} pings per target)";
            _updateTimer.Start();

            // Auto-stop after configured pings
            _autoStopCts = new CancellationTokenSource();
            _ = StartAutoStopCountdownAsync(_autoStopCts.Token);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Start failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void StopButton_Click(object sender, RoutedEventArgs e)
    {
        await StopTest();
    }

    private async Task StopTest()
    {
        if (_isStopping)
        {
            return;
        }

        _isStopping = true;
        StopButton.IsEnabled = false;
        try
        {
            _autoStopCts?.Cancel();
            _autoStopCts?.Dispose();
            _autoStopCts = null;

            await _controller.StopAsync();
            
            // Wait for traceroutes to complete (with timeout)
            StatusTextBlock.Text = "Waiting for traceroutes to complete...";
            await _controller.WaitForTraceroutesAsync(timeoutMs: 15000);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Stop failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _updateTimer.Stop();
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            StatusTextBlock.Text = "Test complete - Showing results summary";
            ShowTestSummary();
            _isStopping = false;
        }
    }

    private async Task StartAutoStopCountdownAsync(CancellationToken cancellationToken)
    {
        try
        {
            var fallbackDelay = _mtrCard != null
                ? TimeSpan.FromMinutes(10)
                : TimeSpan.FromSeconds(_maxPings + 30);
            await Task.Delay(fallbackDelay, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (StopButton.IsEnabled)
            {
                var stopOperation = Dispatcher.InvokeAsync(() => StopTest());
                await stopOperation.Task.Unwrap();
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when the run is stopped manually or replaced by a new run.
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowClose)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;

        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        _ = ShutdownAndCloseAsync();
    }

    private async Task ShutdownAndCloseAsync()
    {
        _updateTimer.Stop();

        _autoStopCts?.Cancel();
        _autoStopCts?.Dispose();
        _autoStopCts = null;

        try
        {
            await _controller.StopAsync();
        }
        catch
        {
            // Best-effort shutdown.
        }

        await Dispatcher.InvokeAsync(() =>
        {
            _allowClose = true;
            Close();
        });
    }

    private void UpdateLiveStats()
    {
        var pingMetrics = _controller.GetMetricsSnapshot();
        bool allMainTargetsDone = true;
        
        // Update ping target cards
        foreach (var kvp in _targetCards)
        {
            if (pingMetrics.TryGetValue(kvp.Key, out var metrics))
            {
                kvp.Value.Update(metrics);
                
                if (metrics.Sent < _maxPings)
                {
                    allMainTargetsDone = false;
                }
            }
        }

        // Check if MTR is done (if active)
        bool mtrDone = true;
        if (_mtrCard != null)
        {
            mtrDone = _controller.IsMtrComplete(_maxPings);
        }

        // Auto-stop when EVERYTHING is done
        if (allMainTargetsDone && mtrDone && StopButton.IsEnabled && !_isStopping)
        {
            _ = StopTest();
        }

        // Update DNS card
        if (_dnsCard != null)
        {
            var dnsMetrics = _controller.GetDnsTimingMetricsSnapshot();
            if (dnsMetrics != null)
            {
                _dnsCard.Update(dnsMetrics);
            }
        }

        // Update HTTP card
        if (_httpCard != null)
        {
            var httpMetrics = _controller.GetHttpTimingMetricsSnapshot();
            if (httpMetrics != null)
            {
                _httpCard.Update(httpMetrics);
            }
        }

        // Update MTR card
        if (_mtrCard != null)
        {
            var mtrHops = _controller.GetMtrResults();
            var newTableBorder = CreateMtrTable(mtrHops);
            var content = newTableBorder.Child;
            newTableBorder.Child = null;
            _mtrCard.Child = content;
        }
    }

    private void ShowTestSummary()
    {
        ResultsPanel.Children.Clear();

        var pingMetrics = _controller.GetMetricsSnapshot();
        var dnsMetrics = _controller.GetDnsTimingMetricsSnapshot();
        var httpMetrics = _controller.GetHttpTimingMetricsSnapshot();
        var tracerouteResults = _controller.GetTracerouteResults();

        // Add session timestamp header
        var sessionStart = _controller.SessionStartedUtc ?? DateTimeOffset.UtcNow;
        var duration = DateTimeOffset.UtcNow - sessionStart;
        var timestampCard = CreateTimestampHeader(sessionStart, duration);
        ResultsPanel.Children.Add(timestampCard);

        // Add connection info card (ISP, public IP, adapter details)
        var connectionCard = CreateConnectionInfoCard();
        ResultsPanel.Children.Add(connectionCard);

        // Create summary header
        var summaryCard = CreateSummaryCard(pingMetrics, dnsMetrics, httpMetrics);
        ResultsPanel.Children.Add(summaryCard);

        // Create chart for each ping target
        foreach (var kvp in pingMetrics.OrderBy(k => k.Key.ToString()))
        {
            var targetName = kvp.Key.ToString();
            if (kvp.Key.Equals(IPAddress.Parse("1.1.1.1"))) targetName = "1.1.1.1 (Cloudflare)";
            else if (kvp.Key.Equals(IPAddress.Parse("8.8.8.8"))) targetName = "8.8.8.8 (Google)";

            var chart = CreateLatencyChart(targetName, kvp.Value);
            ResultsPanel.Children.Add(chart);
        }

        // Create DNS chart if enabled
        if (dnsMetrics != null && dnsMetrics.Count > 0)
        {
            var dnsChart = CreateTimingChart(
                $"System DNS Lookup ({_controller.DnsHost})",
                dnsMetrics,
                "Uses the OS resolver path and may include local cache hits.");
            ResultsPanel.Children.Add(dnsChart);
        }

        // Create HTTP chart if enabled
        if (httpMetrics != null && httpMetrics.Count > 0)
        {
            var httpChart = CreateTimingChart(
                $"Fresh HTTP Time to Headers ({_controller.HttpUrl})",
                httpMetrics,
                "Each sample opens a fresh request path to response headers instead of reusing an existing connection.");
            ResultsPanel.Children.Add(httpChart);
        }

        // Add MTR / Traceroute Section
        var mtrHops = _controller.GetMtrResults();
        if (mtrHops.Any())
        {
            ResultsPanel.Children.Add(CreateMtrTable(mtrHops));
        }
        else
        {
            // Fallback to old traceroute display if MTR didn't run (e.g. only gateway selected)
            foreach (var traceroute in tracerouteResults.OrderBy(t => t.Destination.ToString()))
            {
                var tracerouteCard = CreateTracerouteChart(traceroute);
                ResultsPanel.Children.Add(tracerouteCard);
            }
        }

        // Create Wi-Fi card if available
        if (_controller.SessionWifiStatus != null)
        {
            var wifiCard = CreateWifiCard(_controller.SessionWifiStatus, _controller.WifiEvents);
            ResultsPanel.Children.Add(wifiCard);
        }
    }

    private Border CreateTimestampHeader(DateTimeOffset sessionStart, TimeSpan duration)
    {
        var localStart = sessionStart.ToLocalTime();
        var text = new TextBlock
        {
            Text = $"📅 Test started: {localStart:yyyy-MM-dd HH:mm:ss}  •  ⏱ Duration: {duration.TotalMinutes:F1} min",
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(250, 250, 250)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16, 10, 16, 10),
            Margin = new Thickness(0, 0, 0, 16),
            Child = text
        };
    }

    private Border CreateConnectionInfoCard()
    {
        var env = _controller.SessionEnvironment;
        var isp = _controller.SessionIspInfo;

        var stack = new StackPanel();

        // Title
        var titleText = new TextBlock
        {
            Text = "🌐 Connection Information",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51)),
            Margin = new Thickness(0, 0, 0, 16)
        };
        stack.Children.Add(titleText);

        // Create a grid with two columns
        var infoGrid = new Grid();
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left column - ISP & Public IP info
        var leftStack = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        
        if (isp != null && isp.Success)
        {
            AddInfoRow(leftStack, "🏢 ISP", isp.Isp ?? "Unknown");
            AddInfoRow(leftStack, "🌍 Public IP", isp.PublicIp ?? "Unknown");
            if (!string.IsNullOrEmpty(isp.Asn))
            {
                AddInfoRow(leftStack, "📡 ASN", isp.Asn);
            }
            if (!string.IsNullOrEmpty(isp.City) || !string.IsNullOrEmpty(isp.Country))
            {
                var location = string.Join(", ", new[] { isp.City, isp.Region, isp.Country }.Where(s => !string.IsNullOrEmpty(s)));
                AddInfoRow(leftStack, "📍 Location", location);
            }
        }
        else
        {
            AddInfoRow(leftStack, "🏢 ISP", "Could not detect (requires internet)");
        }

        Grid.SetColumn(leftStack, 0);
        infoGrid.Children.Add(leftStack);

        // Right column - Local network info
        var rightStack = new StackPanel();

        if (env != null)
        {
            AddInfoRow(rightStack, "💻 Machine", env.MachineName);
            AddInfoRow(rightStack, "🔗 Gateway", env.DetectedDefaultGatewayIPv4 ?? "Not detected");

            // Find primary adapter (one with gateway)
            var primaryAdapter = env.NetworkAdapters
                .Where(a => a.Status == "Up" && a.Gateways.Count > 0)
                .FirstOrDefault();

            if (primaryAdapter != null)
            {
                AddInfoRow(rightStack, "🔌 Adapter", primaryAdapter.Name);
                var speedMbps = primaryAdapter.Speed / 1_000_000;
                AddInfoRow(rightStack, "⚡ Speed", speedMbps > 0 ? $"{speedMbps} Mbps" : "Unknown");
                
                var localIp = primaryAdapter.IpAddresses.FirstOrDefault(ip => ip.Contains('.'));
                if (!string.IsNullOrEmpty(localIp))
                {
                    AddInfoRow(rightStack, "🏠 Local IP", localIp);
                }

                var dnsServers = string.Join(", ", primaryAdapter.DnsServers.Take(2));
                if (!string.IsNullOrEmpty(dnsServers))
                {
                    AddInfoRow(rightStack, "📋 DNS", dnsServers);
                }
            }
        }

        Grid.SetColumn(rightStack, 1);
        infoGrid.Children.Add(rightStack);

        stack.Children.Add(infoGrid);

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(227, 242, 253)), // Light blue
            BorderBrush = new SolidColorBrush(Color.FromRgb(144, 202, 249)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24),
            Margin = new Thickness(0, 0, 0, 20),
            Child = stack
        };
    }

    private Border CreateWifiCard(WifiInfo wifi, IEnumerable<WifiEvent> events)
    {
        var stack = new StackPanel();

        // Title
        var titleText = new TextBlock
        {
            Text = "📶 Wi-Fi Status",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51)),
            Margin = new Thickness(0, 0, 0, 16)
        };
        stack.Children.Add(titleText);

        // Info Grid
        var infoGrid = new Grid();
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftStack = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        AddInfoRow(leftStack, "SSID", wifi.Ssid);
        AddInfoRow(leftStack, "BSSID", wifi.Bssid);
        AddInfoRow(leftStack, "Interface", wifi.InterfaceDescription);
        AddInfoRow(leftStack, "State", wifi.State);
        AddInfoRow(leftStack, "Security", wifi.Security);
        
        Grid.SetColumn(leftStack, 0);
        infoGrid.Children.Add(leftStack);

        var rightStack = new StackPanel();
        AddInfoRow(rightStack, "Signal", $"{wifi.SignalQuality}%");
        AddInfoRow(rightStack, "Band", $"{wifi.Band} (Ch {wifi.Channel})");
        AddInfoRow(rightStack, "PHY Type", wifi.PhyType);
        AddInfoRow(rightStack, "Rx Rate", $"{wifi.RxRateMbps} Mbps");
        AddInfoRow(rightStack, "Tx Rate", $"{wifi.TxRateMbps} Mbps");

        Grid.SetColumn(rightStack, 1);
        infoGrid.Children.Add(rightStack);

        stack.Children.Add(infoGrid);

        // Signal Bar
        var signalBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = wifi.SignalQuality,
            Height = 8,
            Margin = new Thickness(0, 16, 0, 0),
            Foreground = wifi.SignalQuality switch
            {
                >= 80 => new SolidColorBrush(Color.FromRgb(76, 175, 80)), // Green
                >= 50 => new SolidColorBrush(Color.FromRgb(255, 152, 0)), // Orange
                _ => new SolidColorBrush(Color.FromRgb(244, 67, 54))      // Red
            }
        };
        stack.Children.Add(signalBar);

        // Events Section
        if (events.Any())
        {
            var eventsHeader = new TextBlock
            {
                Text = "Wi-Fi Events",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 20, 0, 8),
                Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51))
            };
            stack.Children.Add(eventsHeader);

            foreach (var evt in events)
            {
                var evtText = new TextBlock
                {
                    Text = $"{evt.Timestamp.ToLocalTime():HH:mm:ss} - {evt.EventType}: {evt.Details}" + (evt.Reason != null ? $" (Reason: {evt.Reason})" : ""),
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(66, 66, 66)),
                    Margin = new Thickness(0, 2, 0, 2),
                    TextWrapping = TextWrapping.Wrap
                };
                stack.Children.Add(evtText);
            }
        }

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(243, 229, 245)), // Light Purple
            BorderBrush = new SolidColorBrush(Color.FromRgb(206, 147, 216)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24),
            Margin = new Thickness(0, 0, 0, 20),
            Child = stack
        };
    }

    private static void AddInfoRow(StackPanel parent, string label, string value)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        
        var labelText = new TextBlock
        {
            Text = label + ":",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(66, 66, 66)),
            Width = 100
        };
        
        var valueText = new TextBlock
        {
            Text = value,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(33, 33, 33)),
            TextWrapping = TextWrapping.Wrap
        };
        
        row.Children.Add(labelText);
        row.Children.Add(valueText);
        parent.Children.Add(row);
    }

    private Border CreateSummaryCard(IReadOnlyDictionary<IPAddress, PingMetrics> pingMetrics, TimingMetrics? dnsMetrics, TimingMetrics? httpMetrics)
    {
        var report = NetworkAnalyzer.Analyze(pingMetrics, dnsMetrics, null, httpMetrics);

        var titleText = new TextBlock
        {
            Text = "Network Test Summary",
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51))
        };

        var ratingText = new TextBlock
        {
            Text = $"Overall Rating: {report.OverallRating}",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 8),
            Foreground = report.OverallSeverity switch
            {
                IssueSeverity.Critical => new SolidColorBrush(Color.FromRgb(211, 47, 47)),
                IssueSeverity.Warning => new SolidColorBrush(Color.FromRgb(255, 152, 0)),
                IssueSeverity.Info => new SolidColorBrush(Color.FromRgb(33, 150, 243)),
                _ => new SolidColorBrush(Color.FromRgb(76, 175, 80))
            }
        };

        var summaryText = new TextBlock
        {
            Text = report.Summary,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            Margin = new Thickness(0, 0, 0, 12)
        };

        var stack = new StackPanel();
        stack.Children.Add(titleText);
        stack.Children.Add(ratingText);
        stack.Children.Add(summaryText);

        if (report.Issues.Any())
        {
            var issuesHeader = new TextBlock
            {
                Text = "Key Findings:",
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 8),
                Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51))
            };
            stack.Children.Add(issuesHeader);

            foreach (var issue in report.Issues.OrderByDescending(i => i.Severity).Take(5))
            {
                var severityIcon = issue.Severity switch
                {
                    IssueSeverity.Critical => "🔴",
                    IssueSeverity.Warning => "⚠️",
                    IssueSeverity.Info => "ℹ️",
                    _ => "✅"
                };

                var issueText = new TextBlock
                {
                    Text = $"{severityIcon} {issue.Description}",
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 4),
                    Foreground = new SolidColorBrush(Color.FromRgb(66, 66, 66))
                };
                stack.Children.Add(issueText);
            }
        }

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(232, 245, 233)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(129, 199, 132)),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(24),
            Margin = new Thickness(0, 0, 0, 20),
            Child = stack
        };
    }

    private Border CreateLatencyChart(string targetName, PingMetrics metrics)
    {
        var titleText = new TextBlock
        {
            Text = targetName,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51)),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var statsText = new TextBlock
        {
            Text = $"Loss: {metrics.LossPercent:F1}%  •  Samples: {metrics.Received}/{metrics.Sent}",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            Margin = new Thickness(0, 0, 0, 16)
        };

        var canvasContainer = new Grid
        {
            Height = 160,
            Margin = new Thickness(0, 0, 0, 12)
        };

        var canvas = new Canvas
        {
            Height = 160
        };
        
        canvas.SizeChanged += (s, e) => 
        {
            if (e.NewSize.Width > 100)
            {
                RenderDualMetricChart(canvas, metrics, e.NewSize.Width - 40);
            }
        };
        
        canvasContainer.Children.Add(canvas);

        var stack = new StackPanel();
        stack.Children.Add(titleText);
        stack.Children.Add(statsText);
        stack.Children.Add(canvasContainer);

        return new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 0, 16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 2,
                Opacity = 0.1
            },
            Child = stack
        };
    }

    private Border CreateTimingChart(string title, TimingMetrics metrics, string? subtitle = null)
    {
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51)),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var statsText = new TextBlock
        {
            Text = $"Success: {metrics.SuccessPercent:F1}%  •  Samples: {metrics.SuccessCount}/{metrics.Count}",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            Margin = new Thickness(0, 0, 0, 12)
        };

        TextBlock? subtitleText = null;
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            subtitleText = new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(120, 120, 120)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
        }

        var canvasContainer = new Grid
        {
            Height = 80,
            Margin = new Thickness(0, 0, 0, 12)
        };

        var canvas = new Canvas
        {
            Height = 80
        };
        
        canvas.SizeChanged += (s, e) => 
        {
            if (e.NewSize.Width > 100)
            {
                RenderTimingChart(canvas, metrics, e.NewSize.Width - 40);
            }
        };
        
        canvasContainer.Children.Add(canvas);

        var stack = new StackPanel();
        stack.Children.Add(titleText);
        stack.Children.Add(statsText);
        if (subtitleText != null)
        {
            stack.Children.Add(subtitleText);
        }
        stack.Children.Add(canvasContainer);

        return new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 0, 16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 2,
                Opacity = 0.1
            },
            Child = stack
        };
    }

    private Border CreateTracerouteChart(TracerouteResult result)
    {
        var titleText = new TextBlock
        {
            Text = $"Traceroute to {result.Destination}",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51)),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var statusIcon = result.ReachedDestination ? "✅" : "⚠️";
        var statusText = result.ReachedDestination ? "Destination reached" : "Destination not reached";
        var statsText = new TextBlock
        {
            Text = $"{statusIcon} {statusText}  •  {result.Hops.Count} hops  •  {result.Timestamp.ToLocalTime():HH:mm:ss}",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            Margin = new Thickness(0, 0, 0, 16)
        };

        var canvasContainer = new Grid
        {
            Margin = new Thickness(0, 0, 0, 12)
        };

        // Calculate height based on number of hops
        var hopCount = result.Hops.Count;
        var rowHeight = 28.0;
        var canvasHeight = hopCount * rowHeight + 20;

        var canvas = new Canvas
        {
            Height = canvasHeight
        };
        
        canvas.SizeChanged += (s, e) => 
        {
            if (e.NewSize.Width > 100)
            {
                RenderTracerouteChart(canvas, result, e.NewSize.Width - 40, rowHeight);
            }
        };
        
        canvasContainer.Children.Add(canvas);

        var stack = new StackPanel();
        stack.Children.Add(titleText);
        stack.Children.Add(statsText);
        stack.Children.Add(canvasContainer);

        return new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 0, 16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 2,
                Opacity = 0.1
            },
            Child = stack
        };
    }

    private Border CreateMtrTable(IReadOnlyList<MtrHopStatus> hops)
    {
        var analysis = MtrAnalyzer.Analyze(hops);
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(255, 255, 255)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(15),
            Margin = new Thickness(0, 0, 0, 15),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.1, Color = Colors.Black }
        };

        var stack = new StackPanel();

        // Title
        var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 15) };
        headerPanel.Children.Add(new TextBlock { Text = "PATH ANALYSIS (MTR)", FontWeight = FontWeights.Bold, FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(80, 80, 80)) });
        stack.Children.Add(headerPanel);

        var interpretationPanel = new StackPanel();
        interpretationPanel.Children.Add(new TextBlock
        {
            Text = analysis.Headline,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetSeverityBrush(analysis.OverallSeverity),
            Margin = new Thickness(0, 0, 0, 6)
        });
        interpretationPanel.Children.Add(new TextBlock
        {
            Text = analysis.Summary,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(90, 90, 90)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        interpretationPanel.Children.Add(new TextBlock
        {
            Text = analysis.Confidence,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(110, 110, 110)),
            TextWrapping = TextWrapping.Wrap
        });

        if (analysis.Findings.Any())
        {
            var findingsPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var finding in analysis.Findings.Take(4))
            {
                findingsPanel.Children.Add(new TextBlock
                {
                    Text = $"{GetSeverityPrefix(finding.Severity)} {finding.Message}",
                    FontSize = 12,
                    Foreground = GetSeverityBrush(finding.Severity),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 5)
                });
            }

            if (analysis.Findings.Count > 4)
            {
                findingsPanel.Children.Add(new TextBlock
                {
                    Text = $"+ {analysis.Findings.Count - 4} more path notes in exported summary",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(110, 110, 110))
                });
            }

            interpretationPanel.Children.Add(findingsPanel);
        }

        stack.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(225, 232, 238)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 14),
            Child = interpretationPanel
        });

        // MTR Grid
        var tableGrid = new Grid();
        // Columns: IP, Loss, Sent, Last, Avg, Best, Wrst, StDev, Jitter
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // IP (Flexible)
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // Loss
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // Sent
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // Last
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // Avg
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // Best
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // Wrst
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // StDev
        tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });  // Jitter

        // Header Row
        int row = 0;
        tableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        
        AddMtrHeader(tableGrid, "HOST", 0);
        AddMtrHeader(tableGrid, "Loss%", 1);
        AddMtrHeader(tableGrid, "Snt", 2);
        AddMtrHeader(tableGrid, "Last", 3);
        AddMtrHeader(tableGrid, "Avg", 4);
        AddMtrHeader(tableGrid, "Best", 5);
        AddMtrHeader(tableGrid, "Wrst", 6);
        AddMtrHeader(tableGrid, "StDev", 7);
        AddMtrHeader(tableGrid, "Jitter", 8);

        row++;

        foreach (var hop in hops)
        {
            tableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            
            var metrics = hop.Metrics;

            // Host/IP (Combined with Hop # like "1.|-- 1.1.1.1")
            var hostText = $"{hop.HopNumber}.|-- ";
            if (!hop.HasAnyReply || hop.Address.Equals(IPAddress.None))
            {
                hostText += "???";
            }
            else
            {
                hostText += hop.Address.ToString();
                if (!string.IsNullOrEmpty(hop.Hostname) && hop.Hostname != hop.Address.ToString())
                {
                    hostText += $" ({hop.Hostname})";
                }
                if (hop.HasAddressVariance)
                {
                    hostText += " [varied]";
                }
            }
            AddMtrCell(tableGrid, hostText, 0, row);

            if (metrics.Sent > 0)
            {
                // Loss
                var lossColor = metrics.LossPercent > 5 ? Colors.Red : (metrics.LossPercent > 0 ? Colors.Orange : Colors.Green);
                AddMtrCell(tableGrid, $"{metrics.LossPercent:F1}%", 1, row, new SolidColorBrush(lossColor));

                // Sent
                AddMtrCell(tableGrid, metrics.Sent.ToString(), 2, row);

                // Last
                var lastText = hop.LastRttMs.HasValue ? $"{hop.LastRttMs:F1}" : "-";
                AddMtrCell(tableGrid, lastText, 3, row);

                // Avg
                AddMtrCell(tableGrid, FormatMtrMetric(metrics.AvgRttMs), 4, row);

                // Best
                AddMtrCell(tableGrid, FormatMtrMetric(metrics.MinRttMs), 5, row);

                // Wrst
                AddMtrCell(tableGrid, FormatMtrMetric(metrics.MaxRttMs), 6, row);

                // StDev
                AddMtrCell(tableGrid, FormatMtrMetric(metrics.StdDevRttMs), 7, row);

                // Jitter
                AddMtrCell(tableGrid, FormatMtrMetric(metrics.AvgJitterMs), 8, row);
            }
            else
            {
                AddMtrCell(tableGrid, "-", 1, row);
                for (int i = 2; i <= 8; i++)
                {
                    AddMtrCell(tableGrid, "-", i, row);
                }
            }

            row++;
        }

        stack.Children.Add(tableGrid);
        card.Child = stack;
        return card;
    }

    private void AddMtrHeader(Grid grid, string text, int col)
    {
        var block = new TextBlock 
        { 
            Text = text, 
            FontWeight = FontWeights.SemiBold, 
            FontSize = 11, 
            Foreground = new SolidColorBrush(Color.FromRgb(120, 120, 120)),
            Margin = new Thickness(5, 0, 5, 5)
        };
        Grid.SetColumn(block, col);
        Grid.SetRow(block, 0);
        grid.Children.Add(block);
    }

    private void AddMtrCell(Grid grid, string text, int col, int row, Brush? foreground = null)
    {
        var block = new TextBlock 
        { 
            Text = text, 
            FontSize = 12, 
            Foreground = foreground ?? Brushes.Black,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 4, 5, 4),
            FontFamily = new FontFamily("Consolas")
        };
        Grid.SetColumn(block, col);
        Grid.SetRow(block, row);
        
        // Add a subtle bottom border for the row
        var border = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(240, 240, 240)), BorderThickness = new Thickness(0, 0, 0, 1) };
        Grid.SetColumn(border, col);
        Grid.SetRow(border, row);
        grid.Children.Add(border);
        
        grid.Children.Add(block);
    }

    private static string FormatMtrMetric(double? value)
    {
        return value.HasValue ? $"{value.Value:F1}" : "-";
    }

    private static Brush GetSeverityBrush(IssueSeverity severity)
    {
        return severity switch
        {
            IssueSeverity.Critical => new SolidColorBrush(Color.FromRgb(183, 28, 28)),
            IssueSeverity.Warning => new SolidColorBrush(Color.FromRgb(230, 81, 0)),
            IssueSeverity.Info => new SolidColorBrush(Color.FromRgb(2, 119, 189)),
            _ => new SolidColorBrush(Color.FromRgb(46, 125, 50))
        };
    }

    private static string GetSeverityPrefix(IssueSeverity severity)
    {
        return severity switch
        {
            IssueSeverity.Critical => "Critical:",
            IssueSeverity.Warning => "Watch:",
            IssueSeverity.Info => "Note:",
            _ => "Good:"
        };
    }

    private void RenderTracerouteChart(Canvas canvas, TracerouteResult result, double availableWidth, double rowHeight)
    {
        canvas.Children.Clear();

        if (result.Hops.Count == 0)
        {
            var noDataText = new TextBlock
            {
                Text = "No hops recorded",
                FontSize = 14,
                Foreground = Brushes.Gray
            };
            Canvas.SetLeft(noDataText, availableWidth / 2 - 60);
            Canvas.SetTop(noDataText, 20);
            canvas.Children.Add(noDataText);
            return;
        }

        // Find max RTT for scaling
        var maxRtt = result.Hops.Where(h => h.RoundTripTimeMs.HasValue).Select(h => h.RoundTripTimeMs!.Value).DefaultIfEmpty(100).Max();
        if (maxRtt < 10) maxRtt = 10; // Minimum scale

        var labelWidth = 50.0;  // Hop number
        var hostWidth = 180.0;  // Hostname/IP
        var barAreaStart = labelWidth + hostWidth;
        var barAreaWidth = availableWidth - barAreaStart - 60; // Leave room for RTT label

        // Gradient for bars
        var hopGradient = new LinearGradientBrush();
        hopGradient.StartPoint = new Point(0, 0);
        hopGradient.EndPoint = new Point(1, 0);
        hopGradient.GradientStops.Add(new GradientStop(Color.FromRgb(255, 167, 38), 0.0));  // Orange
        hopGradient.GradientStops.Add(new GradientStop(Color.FromRgb(255, 112, 67), 1.0)); // Deep orange

        foreach (var hop in result.Hops)
        {
            var y = (hop.Hop - 1) * rowHeight;

            // Hop number
            var hopLabel = new TextBlock
            {
                Text = hop.Hop.ToString(),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
                Width = labelWidth - 10
            };
            Canvas.SetLeft(hopLabel, 0);
            Canvas.SetTop(hopLabel, y + 4);
            canvas.Children.Add(hopLabel);

            // Host/IP
            string hostDisplay;
            if (hop.TimedOut)
            {
                hostDisplay = "* * *";
            }
            else if (!string.IsNullOrEmpty(hop.Hostname) && hop.Hostname != hop.Address?.ToString())
            {
                hostDisplay = $"{hop.Hostname}";
            }
            else
            {
                hostDisplay = hop.Address?.ToString() ?? "*";
            }

            var hostLabel = new TextBlock
            {
                Text = hostDisplay,
                FontSize = 11,
                Foreground = hop.TimedOut 
                    ? new SolidColorBrush(Color.FromRgb(158, 158, 158))
                    : new SolidColorBrush(Color.FromRgb(66, 66, 66)),
                FontStyle = hop.TimedOut ? FontStyles.Italic : FontStyles.Normal,
                Width = hostWidth - 10,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Canvas.SetLeft(hostLabel, labelWidth);
            Canvas.SetTop(hostLabel, y + 4);
            if (!hop.TimedOut && hop.Address != null)
            {
                ToolTipService.SetToolTip(hostLabel, $"{hop.Address}\n{hop.Hostname ?? ""}");
            }
            canvas.Children.Add(hostLabel);

            // Latency bar
            if (hop.RoundTripTimeMs.HasValue)
            {
                var barWidth = Math.Max(4, (hop.RoundTripTimeMs.Value / maxRtt) * barAreaWidth);
                
                var bar = new System.Windows.Shapes.Rectangle
                {
                    Width = barWidth,
                    Height = 18,
                    Fill = hopGradient,
                    RadiusX = 4,
                    RadiusY = 4,
                    Cursor = Cursors.Hand
                };
                Canvas.SetLeft(bar, barAreaStart);
                Canvas.SetTop(bar, y + 2);
                ToolTipService.SetToolTip(bar, $"Hop {hop.Hop}: {hop.RoundTripTimeMs.Value}ms\n{hop.Address}\n{hop.Hostname ?? ""}");
                canvas.Children.Add(bar);

                // RTT value
                var rttLabel = new TextBlock
                {
                    Text = $"{hop.RoundTripTimeMs.Value}ms",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102))
                };
                Canvas.SetLeft(rttLabel, barAreaStart + barWidth + 8);
                Canvas.SetTop(rttLabel, y + 4);
                canvas.Children.Add(rttLabel);
            }
            else if (!hop.TimedOut)
            {
                var noRttLabel = new TextBlock
                {
                    Text = "-",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromRgb(158, 158, 158))
                };
                Canvas.SetLeft(noRttLabel, barAreaStart);
                Canvas.SetTop(noRttLabel, y + 4);
                canvas.Children.Add(noRttLabel);
            }
        }
    }

    private void RenderDualMetricChart(Canvas canvas, PingMetrics metrics, double availableWidth)
    {
        canvas.Children.Clear();

        if (!metrics.AvgRttMs.HasValue || !metrics.MinRttMs.HasValue || !metrics.MaxRttMs.HasValue)
        {
            var noDataText = new TextBlock
            {
                Text = "No successful samples",
                FontSize = 14,
                Foreground = Brushes.Gray
            };
            Canvas.SetLeft(noDataText, availableWidth / 2 - 80);
            Canvas.SetTop(noDataText, 70);
            canvas.Children.Add(noDataText);
            return;
        }

        // === LATENCY SECTION ===
        var latencyLabel = new TextBlock
        {
            Text = "LATENCY",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102))
        };
        Canvas.SetLeft(latencyLabel, 0);
        Canvas.SetTop(latencyLabel, 0);
        canvas.Children.Add(latencyLabel);

        var minLat = metrics.MinRttMs.Value;
        var avgLat = metrics.AvgRttMs.Value;
        var p95Lat = metrics.P95RttMs ?? avgLat;
        var maxLat = metrics.MaxRttMs.Value;

        var latScale = maxLat > 0 ? availableWidth / maxLat : 1.0;
        var latBarY = 20.0;
        var barHeight = 24.0;

        // Latency gradient
        var latGradient = new LinearGradientBrush();
        latGradient.StartPoint = new Point(0, 0);
        latGradient.EndPoint = new Point(1, 0);
        latGradient.GradientStops.Add(new GradientStop(Color.FromRgb(66, 165, 245), 0.0));
        latGradient.GradientStops.Add(new GradientStop(Color.FromRgb(30, 136, 229), 1.0));

        // Background track
        var latTrack = new System.Windows.Shapes.Rectangle
        {
            Width = availableWidth,
            Height = 6,
            Fill = new SolidColorBrush(Color.FromRgb(240, 240, 240)),
            RadiusX = 3,
            RadiusY = 3
        };
        Canvas.SetLeft(latTrack, 0);
        Canvas.SetTop(latTrack, latBarY + 9);
        canvas.Children.Add(latTrack);

        // Min to Max whisker
        var latWhisker = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(2, (maxLat - minLat) * latScale),
            Height = 3,
            Fill = new SolidColorBrush(Color.FromRgb(176, 190, 197)),
            Cursor = Cursors.Hand
        };
        Canvas.SetLeft(latWhisker, minLat * latScale);
        Canvas.SetTop(latWhisker, latBarY + 10.5);
        ToolTipService.SetToolTip(latWhisker, $"Latency Range\nMin: {minLat:F1}ms\nMax: {maxLat:F1}ms\nSpread: {(maxLat - minLat):F1}ms");
        canvas.Children.Add(latWhisker);

        // Avg to P95 box with gradient
        var latBox = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(3, (p95Lat - avgLat) * latScale),
            Height = barHeight,
            Fill = latGradient,
            RadiusX = 4,
            RadiusY = 4,
            Cursor = Cursors.Hand,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromArgb(60, 0, 0, 0),
                BlurRadius = 6,
                ShadowDepth = 2,
                Opacity = 0.3
            }
        };
        Canvas.SetLeft(latBox, avgLat * latScale);
        Canvas.SetTop(latBox, latBarY);
        ToolTipService.SetToolTip(latBox, $"Latency Distribution\nAverage: {avgLat:F1}ms\n95th Percentile: {p95Lat:F1}ms\nStd Dev: {metrics.StdDevRttMs ?? 0:F1}ms\n\n95% of pings fall within this range.");
        canvas.Children.Add(latBox);

        // Average marker
        var latAvgLine = new System.Windows.Shapes.Rectangle
        {
            Width = 3,
            Height = barHeight + 4,
            Fill = new SolidColorBrush(Color.FromRgb(13, 71, 161)),
            Cursor = Cursors.Hand,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromArgb(80, 0, 0, 0),
                BlurRadius = 4,
                ShadowDepth = 1
            }
        };
        Canvas.SetLeft(latAvgLine, avgLat * latScale - 1.5);
        Canvas.SetTop(latAvgLine, latBarY - 2);
        ToolTipService.SetToolTip(latAvgLine, $"Average Latency: {avgLat:F1}ms\n\n{metrics.Received} successful pings\nPacket loss: {metrics.LossPercent:F1}%");
        canvas.Children.Add(latAvgLine);

        // Latency value badge
        var latValueBg = new System.Windows.Shapes.Rectangle
        {
            Width = 70,
            Height = 22,
            Fill = new SolidColorBrush(Color.FromRgb(21, 101, 192)),
            RadiusX = 11,
            RadiusY = 11
        };
        Canvas.SetLeft(latValueBg, Math.Max(5, Math.Min(availableWidth - 75, avgLat * latScale - 35)));
        Canvas.SetTop(latValueBg, latBarY + 28);
        canvas.Children.Add(latValueBg);

        var latValue = new TextBlock
        {
            Text = $"{avgLat:F0} ms",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
            Width = 70
        };
        Canvas.SetLeft(latValue, Math.Max(5, Math.Min(availableWidth - 75, avgLat * latScale - 35)));
        Canvas.SetTop(latValue, latBarY + 31);
        canvas.Children.Add(latValue);

        // === JITTER SECTION ===
        if (metrics.AvgJitterMs.HasValue)
        {
            var jitterLabel = new TextBlock
            {
                Text = "JITTER",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102))
            };
            Canvas.SetLeft(jitterLabel, 0);
            Canvas.SetTop(jitterLabel, 80);
            canvas.Children.Add(jitterLabel);

            var avgJit = metrics.AvgJitterMs.Value;
            var p95Jit = metrics.P95JitterMs ?? avgJit;
            var maxJit = metrics.MaxJitterMs ?? p95Jit;

            var jitScale = maxJit > 0 ? availableWidth / maxJit : 1.0;
            var jitBarY = 100.0;

            // Jitter gradient
            var jitGradient = new LinearGradientBrush();
            jitGradient.StartPoint = new Point(0, 0);
            jitGradient.EndPoint = new Point(1, 0);
            jitGradient.GradientStops.Add(new GradientStop(Color.FromRgb(129, 199, 132), 0.0));
            jitGradient.GradientStops.Add(new GradientStop(Color.FromRgb(76, 175, 80), 1.0));

            // Background track
            var jitTrack = new System.Windows.Shapes.Rectangle
            {
                Width = availableWidth,
                Height = 6,
                Fill = new SolidColorBrush(Color.FromRgb(240, 240, 240)),
                RadiusX = 3,
                RadiusY = 3
            };
            Canvas.SetLeft(jitTrack, 0);
            Canvas.SetTop(jitTrack, jitBarY + 9);
            canvas.Children.Add(jitTrack);

            // Max whisker
            var jitWhisker = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(2, maxJit * jitScale),
                Height = 3,
                Fill = new SolidColorBrush(Color.FromRgb(176, 190, 197)),
                Cursor = Cursors.Hand
            };
            Canvas.SetLeft(jitWhisker, 0);
            Canvas.SetTop(jitWhisker, jitBarY + 10.5);
            ToolTipService.SetToolTip(jitWhisker, $"Jitter Range\nMax: {maxJit:F1}ms");
            canvas.Children.Add(jitWhisker);

            // Avg to P95 box
            var jitBox = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(3, (p95Jit - avgJit) * jitScale),
                Height = barHeight,
                Fill = jitGradient,
                RadiusX = 4,
                RadiusY = 4,
                Cursor = Cursors.Hand,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Color.FromArgb(60, 0, 0, 0),
                    BlurRadius = 6,
                    ShadowDepth = 2,
                    Opacity = 0.3
                }
            };
            Canvas.SetLeft(jitBox, avgJit * jitScale);
            Canvas.SetTop(jitBox, jitBarY);
            ToolTipService.SetToolTip(jitBox, $"Jitter Distribution\nAverage: {avgJit:F1}ms\n95th Percentile: {p95Jit:F1}ms\nMax: {maxJit:F1}ms\n\nJitter measures latency variation.\nLower is better.");
            canvas.Children.Add(jitBox);

            // Average marker
            var jitAvgLine = new System.Windows.Shapes.Rectangle
            {
                Width = 3,
                Height = barHeight + 4,
                Fill = new SolidColorBrush(Color.FromRgb(46, 125, 50)),
                Cursor = Cursors.Hand,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Color.FromArgb(80, 0, 0, 0),
                    BlurRadius = 4,
                    ShadowDepth = 1
                }
            };
            Canvas.SetLeft(jitAvgLine, avgJit * jitScale - 1.5);
            Canvas.SetTop(jitAvgLine, jitBarY - 2);
            ToolTipService.SetToolTip(jitAvgLine, $"Average Jitter: {avgJit:F1}ms\n\n{(avgJit < 10 ? "Excellent" : avgJit < 20 ? "Good" : avgJit < 50 ? "Fair" : "Poor")} stability");
            canvas.Children.Add(jitAvgLine);

            // Jitter value badge with color coding
            var jitColor = avgJit < 10 ? Color.FromRgb(56, 142, 60) :
                          avgJit < 20 ? Color.FromRgb(124, 179, 66) :
                          avgJit < 50 ? Color.FromRgb(255, 152, 0) :
                          Color.FromRgb(211, 47, 47);

            var jitValueBg = new System.Windows.Shapes.Rectangle
            {
                Width = 70,
                Height = 22,
                Fill = new SolidColorBrush(jitColor),
                RadiusX = 11,
                RadiusY = 11
            };
            Canvas.SetLeft(jitValueBg, Math.Max(5, Math.Min(availableWidth - 75, avgJit * jitScale - 35)));
            Canvas.SetTop(jitValueBg, jitBarY + 28);
            canvas.Children.Add(jitValueBg);

            var jitValue = new TextBlock
            {
                Text = $"{avgJit:F0} ms",
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center,
                Width = 70
            };
            Canvas.SetLeft(jitValue, Math.Max(5, Math.Min(availableWidth - 75, avgJit * jitScale - 35)));
            Canvas.SetTop(jitValue, jitBarY + 31);
            canvas.Children.Add(jitValue);
        }
    }

    private void RenderTimingChart(Canvas canvas, TimingMetrics metrics, double availableWidth)
    {
        canvas.Children.Clear();

        if (!metrics.AvgMs.HasValue || !metrics.MinMs.HasValue || !metrics.MaxMs.HasValue)
        {
            var noDataText = new TextBlock
            {
                Text = "No successful samples",
                FontSize = 14,
                Foreground = Brushes.Gray
            };
            Canvas.SetLeft(noDataText, availableWidth / 2 - 80);
            Canvas.SetTop(noDataText, 30);
            canvas.Children.Add(noDataText);
            return;
        }

        var min = metrics.MinMs.Value;
        var avg = metrics.AvgMs.Value;
        var p95 = metrics.P95Ms ?? avg;
        var max = metrics.MaxMs.Value;

        var scale = max > 0 ? availableWidth / max : 1.0;
        var barY = 30.0;
        var barHeight = 24.0;

        // Gradient for timing bars (purple/violet theme)
        var gradient = new LinearGradientBrush();
        gradient.StartPoint = new Point(0, 0);
        gradient.EndPoint = new Point(1, 0);
        gradient.GradientStops.Add(new GradientStop(Color.FromRgb(149, 117, 205), 0.0));
        gradient.GradientStops.Add(new GradientStop(Color.FromRgb(103, 58, 183), 1.0));

        // Background track
        var track = new System.Windows.Shapes.Rectangle
        {
            Width = availableWidth,
            Height = 6,
            Fill = new SolidColorBrush(Color.FromRgb(240, 240, 240)),
            RadiusX = 3,
            RadiusY = 3
        };
        Canvas.SetLeft(track, 0);
        Canvas.SetTop(track, barY + 9);
        canvas.Children.Add(track);

        // Min to Max range
        var whisker = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(2, (max - min) * scale),
            Height = 3,
            Fill = new SolidColorBrush(Color.FromRgb(176, 190, 197)),
            Cursor = Cursors.Hand
        };
        Canvas.SetLeft(whisker, min * scale);
        Canvas.SetTop(whisker, barY + 10.5);
        ToolTipService.SetToolTip(whisker, $"Successful Sample Time Range\nMin: {min:F1}ms\nMax: {max:F1}ms\nSpread: {(max - min):F1}ms");
        canvas.Children.Add(whisker);

        // Avg to P95 box with gradient
        var box = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(3, (p95 - avg) * scale),
            Height = barHeight,
            Fill = gradient,
            RadiusX = 4,
            RadiusY = 4,
            Cursor = Cursors.Hand,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromArgb(60, 0, 0, 0),
                BlurRadius = 6,
                ShadowDepth = 2,
                Opacity = 0.3
            }
        };
        Canvas.SetLeft(box, avg * scale);
        Canvas.SetTop(box, barY);
        ToolTipService.SetToolTip(box, $"Successful Sample Time Distribution\nAverage: {avg:F1}ms\n95th Percentile: {p95:F1}ms\nSuccess Rate: {metrics.SuccessPercent:F1}%\n\n95% of successful samples completed within this range.");
        canvas.Children.Add(box);

        // Average marker
        var avgLine = new System.Windows.Shapes.Rectangle
        {
            Width = 3,
            Height = barHeight + 4,
            Fill = new SolidColorBrush(Color.FromRgb(69, 39, 160)),
            Cursor = Cursors.Hand,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Color.FromArgb(80, 0, 0, 0),
                BlurRadius = 4,
                ShadowDepth = 1
            }
        };
        Canvas.SetLeft(avgLine, avg * scale - 1.5);
        Canvas.SetTop(avgLine, barY - 2);
        ToolTipService.SetToolTip(avgLine, $"Average Successful Sample Time: {avg:F1}ms\n\n{metrics.SuccessCount} successful\n{metrics.Count - metrics.SuccessCount} failed");
        canvas.Children.Add(avgLine);

        // Value badge
        var valueBg = new System.Windows.Shapes.Rectangle
        {
            Width = 70,
            Height = 22,
            Fill = new SolidColorBrush(Color.FromRgb(94, 53, 177)),
            RadiusX = 11,
            RadiusY = 11
        };
        Canvas.SetLeft(valueBg, Math.Max(5, Math.Min(availableWidth - 75, avg * scale - 35)));
        Canvas.SetTop(valueBg, barY - 28);
        canvas.Children.Add(valueBg);

        var value = new TextBlock
        {
            Text = $"{avg:F0} ms",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center,
            Width = 70
        };
        Canvas.SetLeft(value, Math.Max(5, Math.Min(availableWidth - 75, avg * scale - 35)));
        Canvas.SetTop(value, barY - 25);
        canvas.Children.Add(value);
    }

    private static int ParsePositiveInt(string? text, int fallback)
    {
        if (int.TryParse(text, out var v) && v > 0)
        {
            return v;
        }
        return fallback;
    }

    private IPAddress? GetCustomIpAddress()
    {
        if (!int.TryParse(IpOctet1.Text, out var o1) || o1 < 0 || o1 > 255) return null;
        if (!int.TryParse(IpOctet2.Text, out var o2) || o2 < 0 || o2 > 255) return null;
        if (!int.TryParse(IpOctet3.Text, out var o3) || o3 < 0 || o3 > 255) return null;
        if (!int.TryParse(IpOctet4.Text, out var o4) || o4 < 0 || o4 > 255) return null;
        
        // Check if all octets are 0 (no custom target)
        if (o1 == 0 && o2 == 0 && o3 == 0 && o4 == 0) return null;
        
        return new IPAddress(new byte[] { (byte)o1, (byte)o2, (byte)o3, (byte)o4 });
    }

    private void IpOctet_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        // Handle dot navigation
        if (e.Text == ".")
        {
            e.Handled = true;
            MoveFocusToNextOctet(sender as TextBox);
            return;
        }

        // Only allow digits
        e.Handled = !char.IsDigit(e.Text, 0);
    }

    private void IpOctet_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb)
        {
            // Auto-advance to next octet when 3 digits entered
            if (tb.Text.Length >= 3)
            {
                // Validate octet value
                if (int.TryParse(tb.Text, out var val) && val <= 255)
                {
                    MoveFocusToNextOctet(tb);
                }
            }
        }
    }

    private void IpOctet_GotFocus(object sender, RoutedEventArgs e)
    {
        (sender as TextBox)?.SelectAll();
    }

    private void IpOctet_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Prevent mouse click from deselecting text if the control is not yet focused
        var tb = sender as TextBox;
        if (tb != null && !tb.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            tb.Focus();
        }
    }

    private void MoveFocusToNextOctet(TextBox? current)
    {
        if (current == null) return;

        if (current == IpOctet1) { IpOctet2.Focus(); }
        else if (current == IpOctet2) { IpOctet3.Focus(); }
        else if (current == IpOctet3) { IpOctet4.Focus(); }
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var baseDir = PickExportFolder();
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                return;
            }

            var outputDir = _controller.ExportEvidence(baseDir);
            MessageBox.Show(this, $"Exported to:\n{outputDir}", "Export complete", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            var details = $"{ex.Message}\n\nType: {ex.GetType().Name}";
            if (ex.InnerException != null)
            {
                details += $"\n\nInner: {ex.InnerException.Message}";
            }
            details += $"\n\nStack:\n{ex.StackTrace}";
            MessageBox.Show(this, details, "Export failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private string? PickExportFolder()
    {
        var defaultRoot = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Stegosaur",
            "Evidence");

        var configuredPath = Stegosaur.Desktop.Properties.Settings.Default.LastExportFolder;
        var initialPath = !string.IsNullOrWhiteSpace(configuredPath)
            ? configuredPath
            : defaultRoot;

        if (!System.IO.Directory.Exists(initialPath))
        {
            System.IO.Directory.CreateDirectory(initialPath);
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose a folder to store Stegosaur evidence exports",
            InitialDirectory = initialPath,
            Multiselect = false
        };

        var result = dialog.ShowDialog(this);
        if (result != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return null;
        }

        Stegosaur.Desktop.Properties.Settings.Default.LastExportFolder = dialog.FolderName;
        Stegosaur.Desktop.Properties.Settings.Default.Save();
        return dialog.FolderName;
    }
}

// Stat card for ping targets
internal class TargetStatsCard
{
    private readonly Border _border;
    private readonly TextBlock _targetText;
    private readonly TextBlock _progressText;
    private readonly ProgressBar _progressBar;
    private readonly TextBlock _lossText;
    private readonly TextBlock _latencyText;
    private readonly TextBlock _jitterText;
    private readonly IPAddress _target;

    public TargetStatsCard(IPAddress target, int maxPings = 100)
    {
        _target = target;
        
        var targetName = target.ToString();
        if (target.Equals(IPAddress.Parse("1.1.1.1"))) targetName = "1.1.1.1 (Cloudflare)";
        else if (target.Equals(IPAddress.Parse("8.8.8.8"))) targetName = "8.8.8.8 (Google)";

        _targetText = new TextBlock
        {
            Text = targetName,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51))
        };

        _progressText = new TextBlock
        {
            Text = "0 pings",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            Margin = new Thickness(0, 4, 0, 0)
        };

        _progressBar = new ProgressBar
        {
            Height = 6,
            Minimum = 0,
            Maximum = maxPings,
            Value = 0,
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(76, 175, 80))
        };

        var statsGrid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var lossBlock = CreateStatBlock("Packet Loss", "—", out _lossText);
        var latencyBlock = CreateStatBlock("Avg Latency", "—", out _latencyText);
        var jitterBlock = CreateStatBlock("Avg Jitter", "—", out _jitterText);

        Grid.SetColumn(lossBlock, 0);
        Grid.SetColumn(latencyBlock, 1);
        Grid.SetColumn(jitterBlock, 2);

        statsGrid.Children.Add(lossBlock);
        statsGrid.Children.Add(latencyBlock);
        statsGrid.Children.Add(jitterBlock);

        var stack = new StackPanel();
        stack.Children.Add(_targetText);
        stack.Children.Add(_progressText);
        stack.Children.Add(_progressBar);
        stack.Children.Add(statsGrid);

        _border = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 0, 16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 2,
                Opacity = 0.1
            },
            Child = stack
        };
    }

    public Border GetControl() => _border;

    public void Update(PingMetrics metrics)
    {
        _progressText.Text = $"{metrics.Sent} pings";
        _progressBar.Value = metrics.Sent; // Progress bar will show relative progress

        // Update loss with color coding
        var lossValue = $"{metrics.LossPercent:F1}%";
        var lossColor = metrics.LossPercent switch
        {
            >= 50 => Color.FromRgb(211, 47, 47),  // Red
            >= 10 => Color.FromRgb(255, 152, 0),  // Orange
            >= 1 => Color.FromRgb(255, 193, 7),   // Amber
            _ => Color.FromRgb(76, 175, 80)       // Green
        };
        UpdateStatValue(_lossText, lossValue, lossColor);

        // Update latency
        if (metrics.AvgRttMs.HasValue)
        {
            var latencyValue = $"{metrics.AvgRttMs:F0} ms";
            var latencyColor = metrics.AvgRttMs.Value switch
            {
                >= 300 => Color.FromRgb(255, 152, 0),  // Orange
                >= 150 => Color.FromRgb(255, 193, 7),   // Amber
                _ => Color.FromRgb(76, 175, 80)         // Green
            };
            UpdateStatValue(_latencyText, latencyValue, latencyColor);
        }

        // Update jitter
        if (metrics.AvgJitterMs.HasValue)
        {
            var jitterValue = $"{metrics.AvgJitterMs:F0} ms";
            var jitterColor = metrics.AvgJitterMs.Value switch
            {
                >= 50 => Color.FromRgb(255, 152, 0),   // Orange
                >= 20 => Color.FromRgb(255, 193, 7),   // Amber
                _ => Color.FromRgb(76, 175, 80)        // Green
            };
            UpdateStatValue(_jitterText, jitterValue, jitterColor);
        }
    }

    private static StackPanel CreateStatBlock(string label, string value, out TextBlock valueBlock)
    {
        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102))
        };

        valueBlock = new TextBlock
        {
            Text = value,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51)),
            Margin = new Thickness(0, 4, 0, 0)
        };

        var stack = new StackPanel();
        stack.Children.Add(labelBlock);
        stack.Children.Add(valueBlock);

        return stack;
    }

    private static void UpdateStatValue(TextBlock textBlock, string value, Color color)
    {
        textBlock.Text = value;
        textBlock.Foreground = new SolidColorBrush(color);
    }
}

// Stat card for DNS/HTTP probes
internal class ProbeStatsCard
{
    private readonly Border _border;
    private readonly TextBlock _titleText;
    private readonly TextBlock _successText;
    private readonly TextBlock _latencyText;

    public ProbeStatsCard(string title, string subtitle)
    {
        _titleText = new TextBlock
        {
            Text = title,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51))
        };

        var subtitleText = new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102)),
            Margin = new Thickness(0, 4, 0, 0)
        };

        var statsGrid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var successBlock = CreateStatBlock("Success Rate", "—", out _successText);
        var latencyBlock = CreateStatBlock("Avg Time", "—", out _latencyText);

        Grid.SetColumn(successBlock, 0);
        Grid.SetColumn(latencyBlock, 1);

        statsGrid.Children.Add(successBlock);
        statsGrid.Children.Add(latencyBlock);

        var stack = new StackPanel();
        stack.Children.Add(_titleText);
        stack.Children.Add(subtitleText);
        stack.Children.Add(statsGrid);

        _border = new Border
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(20),
            Margin = new Thickness(0, 0, 0, 16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 2,
                Opacity = 0.1
            },
            Child = stack
        };
    }

    public Border GetControl() => _border;

    public void Update(TimingMetrics metrics)
    {
        var successValue = $"{metrics.SuccessPercent:F1}%";
        var successColor = metrics.SuccessPercent switch
        {
            < 50 => Color.FromRgb(211, 47, 47),   // Red
            < 85 => Color.FromRgb(255, 152, 0),   // Orange
            < 95 => Color.FromRgb(255, 193, 7),   // Amber
            _ => Color.FromRgb(76, 175, 80)       // Green
        };
        UpdateStatValue(_successText, successValue, successColor);

        if (metrics.AvgMs.HasValue)
        {
            var latencyValue = $"{metrics.AvgMs:F0} ms";
            var latencyColor = Color.FromRgb(33, 150, 243); // Blue
            UpdateStatValue(_latencyText, latencyValue, latencyColor);
        }
    }

    private static StackPanel CreateStatBlock(string label, string value, out TextBlock valueBlock)
    {
        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(102, 102, 102))
        };

        valueBlock = new TextBlock
        {
            Text = value,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(51, 51, 51)),
            Margin = new Thickness(0, 4, 0, 0)
        };

        var stack = new StackPanel();
        stack.Children.Add(labelBlock);
        stack.Children.Add(valueBlock);

        return stack;
    }

    private static void UpdateStatValue(TextBlock textBlock, string value, Color color)
    {
        textBlock.Text = value;
        textBlock.Foreground = new SolidColorBrush(color);
    }
}