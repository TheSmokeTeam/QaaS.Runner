# Packet loopback integration test

Use an isolated bench with TX and RX connected by a cable or a transparent bridge. The two PCAPs contain four synthetic 60-byte Ethernet frames with locally administered addresses. The last payload byte is the ordinal 0 through 3. The second frame goes to UDP port 49002. The other three go to port 49001.

## Build the coordinated branches

Run these commands from the parent directory containing the three checkouts. These versions identify private test packages. Use a clean directory for each package build.

```sh
feed="$(mktemp -d)"
dotnet pack QaaS.Framework/QaaS.Framework.sln -p:Version=1.9.0-pcap.5 -o "$feed"
dotnet pack QaaS.Common.Generators/QaaS.Common.Generators -p:Version=3.6.0-pcap.1 -p:RestoreAdditionalProjectSources="$feed" -o "$feed"
dotnet build QaaS.Runner/QaaS.Runner.E2ETests -p:RestoreAdditionalProjectSources="$feed"
```

## Check first capture, order and filtering

Run from `QaaS.Runner/QaaS.Runner.E2ETests`. Copy `Variables/packet.example.yaml` outside the checkout and set the host key fingerprint, authentication, operating system, tool paths, writable replay directory and interface identifiers for the bench. Use a separate variables file per bench. Both packet tools must already work under the SSH account.

```sh
dotnet run --no-build -- run Cases/Packet/packet.qaas.yaml -w /path/to/bench.yaml
```

Check that `FirstFrameAndOrder` passes. It requires all four sends, no action failures and exactly three captured frames. It checks bytes against inputs 0, 2 and 3 in that order and verifies timestamps, lengths, sequence indexes and UDP destination ports. Repeat on Linux and Windows.

## Check cancellation and cleanup

1. Make a test copy of the scenario outside the repository. For the publisher, use a single burst of four frames at one packet per second. Set both action durations to 30 seconds and the consumer timeout to 35000 milliseconds.
2. In a second SSH session, record the initial tool processes and files in the dedicated replay directory. On Linux use `ps -C dumpcap,tcpreplay -o pid,args` and `ls -la`. On Windows use `Get-Process dumpcap,tcpreplay -ErrorAction SilentlyContinue` and `Get-ChildItem`.
3. Run the test copy from the same project directory. Press Ctrl+C while the first replay is active. Verify the two processes for this run are gone and the directory contains no additional `qaas-replay-*.pcap` files. Leave unrelated processes untouched.
4. Rerun the original scenario. Require the same three matches in order.
