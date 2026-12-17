locals {
  worker_module = "analytics-relay.mjs"
  # Match the runtime files covered by the contract revision check in build.yml.
  worker_modules = sort([
    for name in fileset("${path.module}/worker", "**/*.mjs") : name
    if !startswith(name, "tests/") && !endswith(name, ".test.mjs")
  ])
  workers_dev_hostname = "${var.worker_name}.${var.workers_dev_subdomain}.workers.dev"
}

resource "cloudflare_worker" "analytics_relay" {
  account_id = var.cloudflare_account_id
  name       = var.worker_name

  observability = {
    enabled            = true
    head_sampling_rate = 1

    logs = {
      enabled            = true
      head_sampling_rate = 1
      invocation_logs    = false
      persist            = true
    }
  }

  subdomain = {
    enabled          = true
    previews_enabled = false
  }
}

resource "cloudflare_worker_version" "analytics_relay" {
  account_id         = var.cloudflare_account_id
  worker_id          = cloudflare_worker.analytics_relay.id
  compatibility_date = "2026-05-24"
  main_module        = local.worker_module

  modules = [
    for filename in local.worker_modules : {
      name         = filename
      content_type = "application/javascript+module"
      content_file = "${path.module}/worker/${filename}"
    }
  ]

  bindings = [
    {
      type = "plain_text"
      name = "POSTHOG_HOST"
      text = var.posthog_host
    },
    {
      type = "secret_text"
      name = "POSTHOG_PROJECT_TOKEN"
      text = var.posthog_project_token
    },
  ]
}

resource "cloudflare_workers_deployment" "analytics_relay" {
  account_id  = var.cloudflare_account_id
  script_name = cloudflare_worker.analytics_relay.name
  strategy    = "percentage"

  versions = [
    {
      percentage = 100
      version_id = cloudflare_worker_version.analytics_relay.id
    },
  ]
}

resource "cloudflare_workers_script_subdomain" "analytics_relay" {
  account_id       = var.cloudflare_account_id
  script_name      = cloudflare_worker.analytics_relay.name
  enabled          = true
  previews_enabled = false

  depends_on = [cloudflare_workers_deployment.analytics_relay]
}
