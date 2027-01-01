# Monitoring templates

A template is a ready-made set of counters, grouped into charts. Open **Templates** in the top bar, pick a template, choose where to apply it, and press **Apply template**.

PerfMon Next starts with an empty workspace: no machines and no counters. Add a server or a cluster first, then apply a template or tick counters yourself. A workspace you saved earlier, and the last workspace you opened or saved, still load as before. You can also start the app with a workspace file: `PerfMonNext.exe C:\path\monitor.workspace.json`.

## Where templates come from

When the template window opens, PerfMon Next downloads `templates/index.json` and the listed template files from the `main` branch of this repository:

`https://raw.githubusercontent.com/EquiByteCZ/perfmon-next/main/templates/`

The download has a short timeout (5 seconds). Each successful download is saved in `%LocalAppData%\PerfMonNext\templates`. If GitHub cannot be reached, the app uses that saved copy, and if there is none, the copies built into the app. The line at the top of the window says which source was used. **Reload** tries GitHub again.

New or changed templates therefore reach users without a new release. Downloaded files are checked strictly (see [Schema](#schema)); a file that fails the check is ignored. Templates are data only: they list counter names and never contain code.

## Applying a template

**Apply to** offers:

- **All machines** in the workspace
- each cluster, meaning all machines added from that cluster (labelled `host · cluster X`)
- each single machine

Before adding anything, the app reads the counter list of each target machine. A counter that does not exist on a machine is skipped on that machine only, and the summary under the window says how many were skipped and which. This matters for counters that depend on a role or a driver, such as the NVIDIA/Mellanox WinOF-2 counters. If the counter list of a machine cannot be read, all counters of the template are added to it and the summary says so.

Applying a template switches **Charts** to **By template**: one chart per template chart, in the order of the template, with the cluster total (if any) drawn next to the per-node series. Counters you added by hand appear in a chart named **Other counters**. The other chart modes (**By counter**, **By machine**, **Combined**) still work. Template charts, cluster totals and the chart assignment are saved in the workspace file. **Remove all** clears them together with the counters.

## Cluster totals

A template counter can ask for a computed series that combines it across the nodes of a cluster. Nodes of the same cluster are the machines added from that cluster. Machines added one by one form one group, shown as **All machines total**. A total is drawn only when the group has at least two machines.

| Mode | How it is computed | Used for |
| --- | --- | --- |
| `sum` | Adds the node values. | Rates and counts: IOPS, bytes/sec |
| `average` | Unweighted mean of the node values. | Percentages, queue lengths |
| `weightedAverage` | Mean of the node values weighted by another counter on the same node and instance, for example read latency weighted by reads/sec. If no reads happened in an interval, the plain average is used. | Latencies |

If a counter uses `*` (every instance except `_Total`), the instances of one node are first combined on that node (summed for `sum`, averaged otherwise) and then combined across nodes.

Watch-Cluster from VMFleet does not show a cluster latency, because a plain average of latencies is misleading when nodes do different amounts of IO. The IO-weighted average avoids that.

Hover the row of a total in the series table to see how it was computed. Removing a node's counter also removes it from the total.

## Shipped templates

| Template | Charts and counters |
| --- | --- |
| **Azure Local – Storage (Watch-FleetCluster style)** | `Cluster CSVFS(_Total)`: `Reads/sec`, `Writes/sec` (IOPS); `Read Bytes/sec`, `Write Bytes/sec` (throughput); `Avg. sec/Read`, `Avg. sec/Write` (latency, cluster average weighted by reads/sec and writes/sec); `Avg. Read Queue Length`, `Avg. Write Queue Length` (cluster average). Cluster totals plus per-node series. Same counters as Watch-Cluster in [VMFleet](https://github.com/microsoft/diskspd/blob/master/Frameworks/VMFleet/WatchCluster.psm1), which reads the `_Total` instance on every node. |
| **Azure Local – Physical disks** | `PhysicalDisk(*)`: `Avg. Disk sec/Read`, `Avg. Disk sec/Write`, `Disk Reads/sec`, `Disk Writes/sec`, `Avg. Disk Queue Length`, `Current Disk Queue Length`, `Disk Read Bytes/sec`, `Disk Write Bytes/sec`. Storage Spaces Direct cache, `Cluster Storage Hybrid Disks(*)`: `Cache Hit Reads/sec`, `Cache Miss Reads/sec`, `Cache Hit Read Bytes/sec`, `Cache Miss Read Bytes/sec`, `Cache Populate Bytes/sec`, `Cache Write Bytes/sec`. `*` lists every disk except `_Total`. |
| **Azure Local – RDMA / network troubleshooting** | `RDMA Activity(*)`: `RDMA Inbound Bytes/sec`, `RDMA Outbound Bytes/sec`, `RDMA Inbound Frames/sec`, `RDMA Outbound Frames/sec`, `RDMA Failed Connection Attempts`, `RDMA Connection Errors`, `RDMA Completion Queue Errors`, `RDMA Active Connections`, `RDMA Accepted Connections`, `RDMA Initiated Connections`. `SMB Direct Connection(*)`: `Bytes Received/sec`, `Bytes Sent/sec`, `Bytes RDMA Read/sec`, `Bytes RDMA Written/sec`, `Stalls (Send Credit)/sec`, `Stalls (Send Queue)/sec`, `Stalls (RDMA Registrations)/sec`, `Stalls (RDMA Read)/sec`. `SMB Client Shares(*)`: `Avg. sec/Read`, `Avg. sec/Write`, `Avg. sec/Data Request`, `Read Bytes transmitted via SMB Direct/sec`, `Write Bytes transmitted via SMB Direct/sec`. `Network Adapter(*)`: `Bytes Received/sec`, `Bytes Sent/sec`, `Packets Received Discarded`, `Packets Outbound Discarded`, `Packets Received Errors`, `Packets Outbound Errors`. Vendor-neutral; for NVIDIA/Mellanox adapters add the next template. |
| **Azure Local – Hyper-V / CPU** | `Hyper-V Hypervisor Logical Processor(_Total)`: `% Total Run Time`, `% Guest Run Time`, `% Hypervisor Run Time` (cluster average), plus `% Total Run Time` for every logical processor. `Hyper-V Virtual Storage Device(*)`: `Latency`, `Read Operations/Sec`, `Write Operations/Sec`, `Read Bytes/sec`, `Write Bytes/sec`. |
| **Mellanox / NVIDIA WinOF-2 troubleshooting** | `Mellanox WinOF-2 Port Traffic`: `KBytes Received/Sec`, `KBytes Sent/Sec`, `Packets Received/Sec`, `Packets Sent/Sec`, `Packets Received Discarded - No Receive WQEs`, `Packets Outbound Discarded`, `Packets Received Errors`, `Packets Outbound Errors`, `Packets Received Bad CRC Error`, `Packets Received Symbol Error`, `Packets Received Frame Length Error`. `Mellanox WinOF-2 Port QoS` (per priority): `KBytes Received/Sec`, `KBytes Sent/Sec`, `Rcv Pause Frames`, `Sent Pause Frames`, `Rcv Pause Duration`, `Sent Pause Duration`, `packets received discarded`. `Mellanox WinOF-2 Port Diagnostics`: `RX PCS Symbol Error phy/Sec`, `RX Error Lane0 phy/Sec`, `RX Error Lane1 phy/Sec`. `Mellanox WinOF-2 Receive Datapath Counters`: `Drops due to completion queue errors`, `Consumed max receives`, `Packets in low resource mode`, `Ecn Marked Packets(Ipv4)`, `Ecn Marked Packets(Ipv6)`. `Mellanox WinOF-2 Transmit Datapath Counters`: `Drops due to completion queue errors`, `Transmit ring is full`. `Mellanox WinOF-2 Diagnostics`: `Packets Received WQE too small`, `Queued Send Packets`, `Link State Change Down Events`, `Minor Stall Watermark Reached`, `Critical Stall Watermark Reached`, `Head of Queue timeout Packet discarded`, `Stalled State Packet discarded`, `Transmission Engine Hang Events`, `Watch Dog Expired/Sec`, `Requester Timeout Received`, `Requester Out of Order Sequence NAK`, `Requester RNR NAK`, `Responder RNR NAK`, `Requester Retry Exceeded Errors`, `Requester QP Transport Retries Exceeded Errors`, `CQ Overflow`, `Requester CQEs with Error`, `Responder CQEs with Error`, `Async EQ Overrun`, `Completion EQ Overrun`. `Mellanox WinOF-2 Diagnostics Ext 1`: `CQ Overrun`, `RoCE Adaptive Retransmission`, `RoCE adaptive retransmission timeouts`, `RoCE Slow Restart`, `RoCE Slow Restart CNPs`. `Mellanox WinOF-2 Congestion Control`: `Notification Point - RoCEv2 ECN Marked Packets`, `Notification Point - CNPs Sent Successfully`, `Reaction Point - Successfully Handled CNP Packets`, `Reaction Point - Ignored CNP Packets`, `Reaction Point - Current Number of Flows`. `Mellanox WinOF-2 VF Port Traffic(*)` (per virtual function, only on hosts where VFs are configured): `Bytes Received/Sec`, `Bytes Sent/Sec`, `Rdma Bytes Received Unicast/Sec`, `Rdma Bytes Sent Unicast/Sec`, `Packets Received Discarded`, `Packets Outbound Discarded`, `Packets Received Errors`, `Packets Outbound Errors`, `Mac Anti-Spoofing Packets Discarded`, `Vlan Anti-Spoofing Packets Discarded`, `RoCE Restrict Packets Discarded`. `Mellanox WinOF-2 VF Diagnostics(*)`: `Packets Received dropped due to lack of receive WQEs`, `Packets Received dropped due to VPort Down`, `Packets Transmitted dropped due to VPort Down`, `CQ Overrun`, `Requester Retry Exceeded Errors`. `RDMA Activity(*)`: `RDMA Failed Connection Attempts`, `RDMA Connection Errors`. All WinOF-2 counters are marked optional and are skipped on nodes without the driver. Names follow the [NVIDIA WinOF-2 user manual, Adapter Cards Counters](https://docs.nvidia.com/networking/display/nvidiawinof2documentationv26150000/Adapter-Cards-Counters) and the driver manifest; where the manual's prose differs from the manifest (for example `Rcv Pause Frames` vs. "Received Pause Frames"), the manifest name is used. The manual notes that some diagnostic counters always read 0 on ConnectX-7 and newer adapters. |

## Schema

`templates/index.json`:

```json
{
  "schemaVersion": 1,
  "templates": [
    { "id": "azure-local-storage", "file": "azure-local-storage.json", "name": "Azure Local – Storage (Watch-FleetCluster style)", "category": "Azure Local" }
  ]
}
```

A template file:

```json
{
  "schemaVersion": 1,
  "id": "azure-local-storage",
  "name": "Azure Local – Storage (Watch-FleetCluster style)",
  "description": "Shown in the template window.",
  "category": "Azure Local",
  "charts": [
    {
      "title": "CSVFS read latency",
      "counters": [
        {
          "object": "Cluster CSVFS",
          "counter": "Avg. sec/Read",
          "instance": "_Total",
          "unit": "s",
          "scale": 1,
          "optional": false,
          "aggregate": { "mode": "weightedAverage", "weightCounter": "Reads/sec" }
        }
      ]
    }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `schemaVersion` | Must be `1`. |
| `id` | Unique id: letters, digits, `-`, `_`, `.`. Must match the index entry. |
| `name` | Name in the template list. |
| `description` | Optional longer text. |
| `category` | Optional group label in the list. |
| `charts[].title` | Chart title, unique within the template. |
| `counters[].object` | Counter set (object) name, for example `Cluster CSVFS`. |
| `counters[].counter` | Counter name. |
| `counters[].instance` | Instance name, `*` for every instance except `_Total`, a prefix ending in `*`, or `""` for single-instance sets. Default `""`. |
| `counters[].scale` | Optional display scale for the chart (default 1). |
| `counters[].unit` | Optional unit hint, shown in the template window. |
| `counters[].optional` | `true` for counters that many machines do not have (vendor or role specific). Missing counters are skipped either way. |
| `counters[].aggregate` | Optional cluster total: `true` or `"sum"`, `"average"`, `"weightedAverage"`, or an object `{ "mode": ..., "weightCounter": ..., "weightInstance": ... }`. `weightInstance` defaults to the counter's own instance. |

The reader rejects unknown properties, duplicate properties, comments, trailing commas, files over 256 KB, and index entries whose `file` is not a plain `.json` file name.

## Contributing a template

1. Copy an existing file in [`templates/`](../templates) and give it a new `id` and file name.
2. Use counter set and counter names exactly as Windows shows them in Performance Monitor. Do not guess names; if a counter is vendor specific, set `"optional": true`.
3. Add the file to `templates/index.json`.
4. Run `dotnet test -c Release`. The tests check that every bundled template and the index pass validation.
5. Open a pull request. Once it is merged to `main`, the template is available to everyone the next time they open **Templates**.
