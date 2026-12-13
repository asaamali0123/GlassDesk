# 11 — Frontend, Dashboards and Visualizations

## 1. Layout, Theme & Accessibility
- **Shared Layout (`Views/Shared/_Layout.cshtml`):** Role-aware navigation, unread notification badge, Light/Dark theme toggle, Urdu RTL (`access.js`), font-size controls, high-contrast mode, and help modal.
- **Offline Chart.js:** Local bundle at `wwwroot/lib/chartjs/chart.umd.min.js` (no external CDN).

## 2. Analytics & Predictive Dashboards
- **Descriptive (`Views/Analytics/Index.cshtml`, `Department.cshtml`, `PrintReport.cshtml`):** Displays 7 indicators, status distribution, monthly/quarterly trends, department comparison, and category demand.
- **Predictive (`Views/Predictions/Index.cshtml`, `Department.cshtml`, `Views/Shared/_SlaRiskDashboardSectionPartial.cshtml`):** Renders Demand Forecast, SLA Delay-Risk Distribution + Active Watchlist, Department Performance Trajectory, and Hotspot Forecast (`k >= 5`), with explicit Provenance & Advisory-Only banners.
- **Browser QA Status:** **NOT VERIFIED** in a live browser during this read-only documentation task.
