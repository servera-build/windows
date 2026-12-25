namespace Servera.Host;

/// <summary>What the helper runs as root inside its Linux, each handed over on the standard input.</summary>
internal static class LinuxScripts
{
    /// <summary>Until Linux has finished starting. A service that failed is not the helper's matter.</summary>
    public const string Started = """
        for turn in $(seq 150); do
          case "$(systemctl is-system-running 2>/dev/null)" in running|degraded) exit 0 ;; esac
          sleep 2
        done
        exit 1
        """;

    /// <summary>
    /// What our own control plane says of itself. All distributions share their ports: another one's would answer as well, so the
    /// container is asked for first.
    /// </summary>
    public static string Health(int port) => $$"""
        [ "$(docker inspect -f '{{"{{.State.Running}}"}}' servera-server 2>/dev/null)" = true ] || exit 1
        curl -fsS --max-time 5 http://127.0.0.1:{{port}}/healthz
        """;

    /// <summary>
    /// Shuts it down as its owner would, so that databases write their last checkpoint. Docker goes first: it stops its containers
    /// with their own signals and times, and starts them again with itself. The installer has them outlive Docker
    /// (live-restore), and then they would be killed with the machine: off for this stop, and on again for the next start.
    /// The bridges of its networks and their rules would stay, because all distributions share one network, and every Servera
    /// gives its first project the same addresses: the next one's apps could not be reached. Docker makes its own again when it
    /// starts.
    /// </summary>
    public const string PowerOff = """
        f=/etc/docker/daemon.json
        if grep -q '"live-restore": true' $f 2>/dev/null; then
          sed -i 's/"live-restore": true/"live-restore": false/' $f && systemctl reload docker && sleep 1
        fi
        networks=$(timeout 20 docker network ls --quiet --filter driver=bridge 2>/dev/null)
        if timeout 120 systemctl stop docker.socket docker.service 2>/dev/null; then
          for id in $networks; do
            ip link delete "br-$id" type bridge 2>/dev/null
            for table in raw nat filter; do
              iptables-save -t $table | grep -w "br-$id" | while read -r _ rule; do iptables -w -t $table -D $rule; done
            done
          done
        fi
        sed -i 's/"live-restore": false/"live-restore": true/' $f 2>/dev/null
        sync
        systemctl poweroff
        """;

    public const string Get = "curl -fsSL --retry 5 --retry-all-errors https://get.servera.build -o /root/servera-get.sh && bash /root/servera-get.sh";

    /// <summary>
    /// The installer, in a unit of its own: it outlives the helper, and a second try follows the one that still runs instead of
    /// starting another beside it. No firewall: its rules would hold for the person's other distributions too.
    /// </summary>
    public static string Install(string name, string get = Get) => $$"""
        log=/var/log/servera-setup.log code=/run/servera-setup.code
        if ! systemctl is-active --quiet servera-setup; then
          rm -f $code; : > $log
          cat > /root/servera-setup.sh <<'SETUP'
        {{get}} --private --no-firewall --node-name {{name}} --yes
        echo $? > /run/servera-setup.code
        SETUP
          systemctl reset-failed servera-setup 2>/dev/null
          systemd-run --quiet --unit=servera-setup --setenv=HOME=/root -p StandardOutput=append:$log -p StandardError=append:$log \
            bash /root/servera-setup.sh || exit 1
        fi
        tail -n +1 -f $log & follow=$!
        while systemctl is-active --quiet servera-setup; do sleep 1; done
        sleep 1; kill $follow
        exit "$(cat $code 2>/dev/null || echo 1)"
        """;
}
