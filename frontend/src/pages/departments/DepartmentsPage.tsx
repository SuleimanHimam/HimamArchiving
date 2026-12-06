import { useTranslation } from 'react-i18next'
import { auth } from '../../lib/auth'
import OrganizationSettings from '../../components/OrganizationSettings'
import DocumentTypesSettings from '../../components/DocumentTypesSettings'
import SitesSettings from '../../components/SitesSettings'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '../../components/ui/tabs'

/** الأقسام — organizational units, their seats, and each department's document types.
 * Moved out of Settings into its own top-level section. */
export default function DepartmentsPage() {
  const { t, i18n } = useTranslation()
  return (
    <div>
      <Tabs defaultValue="units" dir={i18n.language === 'ar' ? 'rtl' : 'ltr'}>
        <TabsList>
          <TabsTrigger value="units">{t('orgAdmin.tabUnits')}</TabsTrigger>
          {auth.hasPermission('Sites.View') && <TabsTrigger value="sites">{t('orgAdmin.tabSites')}</TabsTrigger>}
          {auth.hasPermission('Documents.View') && <TabsTrigger value="docTypes">{t('orgAdmin.tabDocTypes')}</TabsTrigger>}
        </TabsList>
        <TabsContent value="units">
          <OrganizationSettings />
        </TabsContent>
        {auth.hasPermission('Sites.View') && (
          <TabsContent value="sites">
            <SitesSettings />
          </TabsContent>
        )}
        {auth.hasPermission('Documents.View') && (
          <TabsContent value="docTypes">
            <DocumentTypesSettings />
          </TabsContent>
        )}
      </Tabs>
    </div>
  )
}
