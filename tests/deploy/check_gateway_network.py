"""Start the API before the fixed-address gateway on a disposable Compose network."""

import copy
import ipaddress
import json
import subprocess
import uuid
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
NETWORK = "gateway-api"
IMAGE = "alpine:3.23"


def docker(*args, model=None):
    result = subprocess.run(
        ["docker", *args], cwd=ROOT, text=True, capture_output=True, timeout=90,
        input=None if model is None else json.dumps(model),
    )
    if result.returncode:
        raise RuntimeError(result.stderr.strip())
    return result.stdout


def main():
    project = f"premarex-network-test-{uuid.uuid4().hex[:8]}"
    actual = json.loads(docker(
        "compose", "-p", project, "--env-file", ".env.example", "config", "--format", "json",
    ))
    api, gateway = (actual["services"][service] for service in ("api", "gateway"))
    network = actual["networks"][NETWORK]
    subnet = ipaddress.ip_network(network["ipam"]["config"][0]["subnet"])
    pool = ipaddress.ip_network(network["ipam"]["config"][0]["ip_range"])
    fixed = ipaddress.ip_address(gateway["networks"][NETWORK]["ipv4_address"])
    assert network["internal"] and pool.subnet_of(subnet) and fixed in subnet and fixed not in pool
    assert str(fixed) == api["environment"]["ReverseProxy__GatewayAddress"]

    model = {
        "services": {
            service: {"image": IMAGE, "command": ["sleep", "120"], "networks": spec["networks"]}
            for service, spec in (("api", api), ("gateway", gateway))
        },
        "networks": {name: actual["networks"][name] for name in ("default", NETWORK)},
    }
    model["services"]["api"]["labels"] = api["labels"]
    model["services"]["gateway"]["depends_on"] = ["api"]
    previous = copy.deepcopy(model)
    del previous["services"]["api"]["labels"]
    del previous["networks"][NETWORK]["ipam"]["config"][0]["ip_range"]

    def compose(*args, config=model):
        return docker("compose", "-p", project, "-f", "-", *args, model=config)

    def endpoint(service):
        container = compose("ps", "-q", service).strip()
        details, = json.loads(docker("inspect", container))
        return details["NetworkSettings"]["Networks"][network["name"]]

    try:
        # The failed deployment can leave containers and a network created with the old IPAM settings.
        compose("up", "-d", "api", config=previous)
        old_id = docker("network", "inspect", "--format", "{{.Id}}", network["name"])
        old_api = compose("ps", "-q", "api", config=previous)
        compose("up", "-d", "--wait", "--wait-timeout", "30")
        assert docker("network", "inspect", "--format", "{{.Id}}", network["name"]) != old_id
        assert compose("ps", "-q", "api") != old_api
        api_endpoint = endpoint("api")
        assert ipaddress.ip_address(api_endpoint["IPAddress"]) in pool
        assert "api-gateway" in api_endpoint["Aliases"]
        assert ipaddress.ip_address(endpoint("gateway")["IPAddress"]) == fixed
        compose("restart", "gateway")
        assert ipaddress.ip_address(endpoint("gateway")["IPAddress"]) == fixed
        print(f"Updated the existing network with API in {pool} and gateway at {fixed}.")
    finally:
        compose("down", "--timeout", "3")


if __name__ == "__main__":
    main()
