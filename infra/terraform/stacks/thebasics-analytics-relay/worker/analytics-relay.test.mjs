import { afterEach } from "node:test";

import { registerDiceTests, registerSceneTests } from "./tests/feature-events.mjs";
import { registerProducerTests } from "./tests/producer-contracts.mjs";
import { registerDeliveryTests } from "./tests/relay-delivery.mjs";
import { restoreRelay } from "./tests/relay-fixtures.mjs";
import { registerSetupWizardTests } from "./tests/setup-wizard.mjs";

afterEach(restoreRelay);

registerSceneTests();
registerProducerTests();
registerDeliveryTests();
registerDiceTests();
registerSetupWizardTests();
